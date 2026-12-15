using System;
using System.Collections.Generic;
using System.Linq;

namespace MinecraftGuardian
{
    public interface IProcessClassifier
    {
        string Classify(string[] args, bool javaImage, string ancestry);
    }

    public sealed class Detection : IProcessClassifier
    {
        private static readonly HashSet<string> JvmOptionsThatTakeValues =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "-cp", "-classpath", "--class-path", "-p", "--module-path",
                "--upgrade-module-path", "--add-modules", "--limit-modules",
                "--add-opens", "--add-exports", "--add-reads", "--patch-module"
            };

        // Only the JVM entry point is considered. A tool that merely mentions a game
        // class in its arguments or that has the Minecraft libraries is insufficient.
        public string Classify(string[] args, bool javaImage, string ancestry)
        {
            if (args == null || args.Length < 2 || !javaImage) return null;
            string classpath = "";
            int index = 1;
            for (; index < args.Length; index++)
            {
                string arg = args[index];
                if (arg == "-jar" || arg == "-m" || arg == "--module" ||
                    arg.StartsWith("@", StringComparison.Ordinal)) return null;
                if (!arg.StartsWith("-", StringComparison.Ordinal)) break;
                if (arg.StartsWith("--class-path=", StringComparison.Ordinal))
                    classpath = arg.Substring("--class-path=".Length);
                if (!JvmOptionsThatTakeValues.Contains(arg)) continue;
                if (++index == args.Length) return null;
                if (arg == "-cp" || arg == "-classpath" || arg == "--class-path")
                    classpath = args[index];
            }
            if (index == args.Length) return null;
            string main = args[index];
            string[] game = args.Skip(index + 1).ToArray();
            bool gameArgs = HasOption(game, "--gameDir") &&
                (HasOption(game, "--assetsDir") || HasOption(game, "--assetIndex") ||
                 HasOption(game, "--version") || HasOption(game, "--accessToken"));
            bool gameLibraries = classpath.Split(';').Select(PathToken).Any(path =>
                path.Contains("/net/minecraft/") || path.Contains("/com/mojang/") ||
                path.Contains("/versions/") ||
                path.Contains("/org/lwjgl/"));
            string target = Option(game, "--launchTarget");
            bool minecraftTarget = target == "forgeclient" || target == "fmlclient" ||
                target == "neoforgeclient" || target == "forge_client" || target == "neoforge_client" || target == "client";
            if ((target != null && target.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0) ||
                game.Any(arg => arg.EndsWith("ServerTweaker", StringComparison.Ordinal))) return null;
            bool launcherWrapper = classpath.Split(';').Select(PathToken).Any(path =>
                path.EndsWith("/newlaunch.jar", StringComparison.Ordinal) || path == "newlaunch.jar");
            switch (main)
            {
                case "net.minecraft.client.main.Main":
                case "net.minecraft.client.Minecraft":
                    return Launcher(ancestry);
                case "net.fabricmc.loader.impl.launch.knot.KnotClient":
                case "net.fabricmc.loader.launch.knot.KnotClient":
                    return "Fabric";
                case "org.quiltmc.loader.impl.launch.knot.KnotClient":
                    return "Quilt";
                case "cpw.mods.modlauncher.Launcher":
                case "cpw.mods.bootstraplauncher.BootstrapLauncher":
                case "net.neoforged.bootstraplauncher.BootstrapLauncher":
                    return minecraftTarget && (gameArgs || gameLibraries) ?
                        (target.StartsWith("neo", StringComparison.Ordinal) ? "NeoForge" : "Forge") : null;
                case "net.minecraft.launchwrapper.Launch":
                    return gameArgs && gameLibraries ? "Legacy modded Minecraft" : null;
                case "org.prismlauncher.EntryPoint":
                case "org.multimc.EntryPoint":
                    return (gameArgs || gameLibraries || launcherWrapper) ? Launcher(ancestry + " " + main) : null;
                case "com.moonsworth.lunar.patcher.LunarMain":
                    return gameArgs || gameLibraries ? "Lunar Client" : null;
                default:
                    return null;
            }
        }

        private static bool HasOption(IEnumerable<string> args, string option)
        {
            return args.Any(arg => arg == option || arg.StartsWith(option + "=", StringComparison.Ordinal));
        }

        private static string Option(IReadOnlyList<string> args, string option)
        {
            for (int i = 0; i < args.Count; i++)
            {
                if (args[i] == option && i + 1 < args.Count) return args[i + 1];
                if (args[i].StartsWith(option + "=", StringComparison.Ordinal))
                    return args[i].Substring(option.Length + 1);
            }
            return null;
        }

        private static string PathToken(string path) => path.Replace('\\', '/').ToLowerInvariant();

        private static string Launcher(string ancestry)
        {
            var hint = (ancestry ?? "").ToLowerInvariant();
            if (hint.Contains("prism")) return "Prism Launcher";
            if (hint.Contains("multimc")) return "MultiMC";
            if (hint.Contains("tlauncher")) return "TLauncher";
            if (hint.Contains("sklauncher")) return "SKlauncher";
            if (hint.Contains("lunar")) return "Lunar Client";
            if (hint.Contains("badlion")) return "Badlion Client";
            if (hint.Contains("modrinth")) return "Modrinth";
            if (hint.Contains("curseforge")) return "CurseForge";
            if (hint.Contains("minecraftlauncher")) return "Minecraft Launcher";
            return "Minecraft Java Edition";
        }
    }
}
