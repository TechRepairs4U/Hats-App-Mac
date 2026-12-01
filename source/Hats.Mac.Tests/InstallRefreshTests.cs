using Hats.Core;
using System.Security.Cryptography;

public static class InstallRefreshTests
{
    public static void Register(Action<string, Action> test, string[] args)
    {
        void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
        void Write(string root, string relative, string value)
        {
            var path = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, value);
        }
        void Scenario(Action<string, string, string> action)
        {
            var root = Path.Combine(Environment.GetEnvironmentVariable("HATS_TEST_ROOT") ?? Path.GetTempPath(), "install-refresh-" + Guid.NewGuid().ToString("N"));
            var pack = Path.Combine(root, "pack"); var card = Path.Combine(root, "card");
            Directory.CreateDirectory(card); Directory.CreateDirectory(Path.Combine(pack, "switch"));
            Write(pack, "atmosphere/package3", "new core"); Write(pack, "bootloader/hekate_ipl.ini", "new HOC boot config");
            action(pack, card, Path.Combine(root, "backup"));
        }
        test("Fresh and existing cards install HOC and new utilities with all support files", () =>
        {
            foreach (bool existing in new[] { false, true }) Scenario((pack, card, backup) =>
            {
                var files = new[] { "atmosphere/kips/hoc.kip", "switch/.overlays/horizon-oc-overlay.ovl", "switch/NewUtility/app.nro", "switch/NewUtility/config.ini", "atmosphere/contents/00ff0000a53bb665/exefs.nsp" };
                foreach (var path in files) { Write(pack, path, "new:" + path); if (existing) Write(card, path, "old:" + path); }
                Write(card, "switch/NewUtility/save.dat", "personal data"); Write(card, "switch/my-game.nro", "unrelated game");
                new Installer().Install(pack, card, backup);
                foreach (var path in files) Assert(File.ReadAllText(Path.Combine(card, path)) == "new:" + path, "Pack file was skipped: " + path);
                Assert(File.ReadAllText(Path.Combine(card, "switch/NewUtility/save.dat")) == "personal data", "Unrelated data changed");
                Assert(File.ReadAllText(Path.Combine(card, "switch/my-game.nro")) == "unrelated game", "Unrelated game changed");
            });
        });
        test("Only Android boot config survives; old boot INIs never overwrite new HOC settings", () => Scenario((pack, card, backup) =>
        {
            foreach (var file in new[] { "android.ini", "00-android.ini", "sys_cfw.ini", "obsolete.ini" }) Write(card, "bootloader/ini/" + file, "old:" + file);
            Write(card, "bootloader/hekate_ipl.ini", "old boot config");
            Write(pack, "bootloader/ini/sys_cfw.ini", "new HOC settings"); Write(pack, "bootloader/ini/android.ini", "generic Android");
            new Installer().Install(pack, card, backup);
            Assert(File.ReadAllText(Path.Combine(card, "bootloader/hekate_ipl.ini")) == "new HOC boot config", "Old hekate config restored");
            Assert(File.ReadAllText(Path.Combine(card, "bootloader/ini/sys_cfw.ini")) == "new HOC settings", "Old INI restored");
            Assert(!File.Exists(Path.Combine(card, "bootloader/ini/obsolete.ini")), "Obsolete INI restored");
            foreach (var file in new[] { "android.ini", "00-android.ini" }) Assert(File.ReadAllText(Path.Combine(card, "bootloader/ini/" + file)) == "old:" + file, "Android config lost");
        }));
        test("HOME Menu theme is backed up and removed; pack and exclusions cannot bring it back", () => Scenario((pack, card, backup) =>
        {
            var theme = InstallPolicy.HomeMenuTheme + "/romfs/lyt/ResidentMenu.szs";
            Write(card, theme, "old incompatible theme"); Write(pack, theme, "pack theme");
            Write(card, "atmosphere/contents/0100000000001001/romfs/keep", "neighbour");
            new Installer().Install(pack, card, backup, [InstallPolicy.HomeMenuTheme]);
            Assert(!Directory.Exists(Path.Combine(card, InstallPolicy.HomeMenuTheme)), "Theme survived");
            Assert(File.ReadAllText(Path.Combine(backup, theme)) == "old incompatible theme", "Theme backup missing");
            Assert(File.ReadAllText(Path.Combine(card, "atmosphere/contents/0100000000001001/romfs/keep")) == "neighbour", "Wrong title touched");
        }));
        var index = Array.IndexOf(args, "--refresh-pack");
        if (index >= 0) test("Every current HATS pack file matches after fresh install and stale-file update", () =>
        {
            var archive = args[index + 1];
            Scenario((_, card, backup) =>
            {
                var unpacked = Path.Combine(Path.GetDirectoryName(card)!, "real-pack"); ArchiveService.Extract(archive, unpacked);
                var pack = InstallPolicy.FindPack(unpacked);
                var exclusionsIndex = Array.IndexOf(args, "--exclusions-file");
                var excludes = exclusionsIndex >= 0 ? ExclusionService.Parse(File.ReadAllText(args[exclusionsIndex + 1])) : [];
                for (int pass = 0; pass < 2; pass++)
                {
                    var plan = new Installer().Install(pack, card, backup + pass, excludes);
                    var expected = Directory.EnumerateFiles(pack, "*", SearchOption.AllDirectories).Select(p => Paths.Relative(pack, p)).ToArray();
                    foreach (var relative in expected)
                    {
                        if (Paths.Under(Paths.Key(relative), InstallPolicy.HomeMenuTheme) || Catalog.Current.Defaults.Concat(excludes).Any(p => Paths.Under(Paths.Key(relative), Paths.Key(p)))) continue;
                        Assert(plan.Copy.Contains(relative), "Current HATS file silently skipped: " + relative);
                        using var input = File.OpenRead(Path.Combine(pack, relative)); using var installed = File.OpenRead(Path.Combine(card, relative));
                        Assert(SHA256.HashData(input).SequenceEqual(SHA256.HashData(installed)), "Installed bytes differ: " + relative);
                    }
                    if (pass == 0) foreach (var relative in expected) Write(card, relative, "stale file");
                }
            });
        });
    }
}
