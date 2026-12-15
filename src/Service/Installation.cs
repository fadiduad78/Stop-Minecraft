using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

namespace MinecraftGuardian
{
    internal static class Installation
    {
        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MinecraftTimeGuardian");
        private static readonly string Shortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Minecraft Time Guardian.lnk");
        private static readonly string[] Binaries =
        {
            "MinecraftGuardian.Admin.exe", "MinecraftGuardian.Core.dll",
            "MinecraftGuardian.Notifications.exe", "MinecraftGuardian.Service.exe"
        };
        private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "MinecraftTimeGuardian";
        private const string Marker = "guardian-install.marker";
        private static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        private static readonly SecurityIdentifier AdminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

        public static int Run(bool install)
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                        throw new UnauthorizedAccessException("Run Install.cmd or Uninstall.cmd with Windows administrator authorization.");

                if (install) Install();
                else Uninstall();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        private static void Install()
        {
            Preflight();
            var existing = FindServicePath();
            if (existing != null)
                throw new InvalidOperationException("A Guardian service already exists. Uninstall it before installing a new release. Data is preserved.");
            string source = AppDomain.CurrentDomain.BaseDirectory;
            foreach (string file in Binaries)
                if (!File.Exists(Path.Combine(source, file)))
                    throw new FileNotFoundException("Extract the complete release before installing. Missing " + file);

            PrepareDirectory(Folder, true);
            PrepareDirectory(Store.Root, false);
            string sidPath = Path.Combine(Store.Root, "account.sid");
            if (!File.Exists(sidPath))
            {
                string account = SelectAccount();
                string sid = ((SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier))).Value;
                WindowsAccount.RequireUser(sid);
                File.WriteAllText(sidPath, sid);
                SetInstallerFileOwner(sidPath);
                Console.WriteLine("Monitoring Windows account " + account);
            }

            foreach (string file in Binaries)
            {
                string input = Path.Combine(source, file);
                string output = Path.Combine(Folder, file);
                RejectLink(output);
                if (!string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(input, output, true);
                    SetInstallerFileOwner(output);
                }
            }

            string service = Path.Combine(Folder, "MinecraftGuardian.Service.exe");
            Sc("create " + Guardian.Name + " binPath= \"\\\"" + service + "\\\"\" start= auto obj= LocalSystem " +
                "DisplayName= \"Minecraft Time Guardian\"");
            try
            {
                Sc("description " + Guardian.Name + " \"Enforces Minecraft Java Edition playtime on the configured Windows account.\"");
                Sc("failure " + Guardian.Name + " reset= 86400 actions= restart/5000/restart/15000/restart/60000");
                Sc("failureflag " + Guardian.Name + " 1");
                ConfigureNotifications(true);
                CreateShortcut();
                using (var controller = new ServiceController(Guardian.Name))
                {
                    controller.Start();
                    controller.WaitForStatus(ServiceControllerStatus.Running, Timeout);
                }
            }
            catch
            {
                try { Uninstall(); }
                catch (Exception ex) { Console.Error.WriteLine("Automatic rollback requires attention: " + ex.Message); }
                throw;
            }
            Console.WriteLine("Guardian installed. Set your password in the dashboard.");
            Console.WriteLine("Notifications start when the monitored user next signs in.");
            using (var dashboard = Process.Start(new ProcessStartInfo(
                Path.Combine(Folder, "MinecraftGuardian.Admin.exe"), "--setup") { UseShellExecute = false }))
                dashboard.WaitForExit();
        }

        private static void Preflight()
        {
            using (var os = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                if (!Environment.Is64BitOperatingSystem || os == null ||
                    !int.TryParse(os.GetValue("CurrentBuildNumber") as string, out int build) || build < 10240 ||
                    !string.Equals(os.GetValue("InstallationType") as string, "Client", StringComparison.OrdinalIgnoreCase))
                    throw new PlatformNotSupportedException("Windows 10 x64 or a newer x64 Windows client is required.");
            using (var framework = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                if ((int)(framework?.GetValue("Release", 0) ?? 0) < 528040)
                    throw new PlatformNotSupportedException(".NET Framework 4.8 or later is required.");
            if (!File.Exists(Path.Combine(Environment.SystemDirectory, "sc.exe")) ||
                Type.GetTypeFromProgID("WScript.Shell") == null)
                throw new PlatformNotSupportedException("Windows Service Control and Windows Script Host are required.");
            using (var wmi = new ServiceController("winmgmt"))
                if (wmi.Status != ServiceControllerStatus.Running)
                    throw new InvalidOperationException("Windows Management Instrumentation must be running.");
        }

        private static string SelectAccount()
        {
            string suggested = null;
            using (var query = new ManagementObjectSearcher("SELECT UserName FROM Win32_ComputerSystem"))
            using (var entries = query.Get())
                foreach (ManagementObject entry in entries)
                    using (entry) suggested = entry["UserName"] as string;
            Console.Write("Existing Windows account to monitor" + (suggested == null ? "" : " [" + suggested + "]") + ": ");
            string answer = Console.ReadLine();
            if (answer == null) throw new InvalidOperationException("Run the installer in an interactive Windows session.");
            if (string.IsNullOrWhiteSpace(answer)) answer = suggested;
            if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException("Enter an existing Windows user account.");
            return answer.Trim();
        }

        private static void PrepareDirectory(string path, bool executable)
        {
            RejectLink(path);
            if (!Directory.Exists(path))
            {
                var security = new DirectorySecurity();
                security.SetOwner(AdminSid);
                security.SetAccessRuleProtection(true, false);
                var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, inherit,
                    PropagationFlags.None, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(AdminSid, FileSystemRights.FullControl, inherit,
                    PropagationFlags.None, AccessControlType.Allow));
                if (executable)
                    security.AddAccessRule(new FileSystemAccessRule(
                        new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute,
                        inherit, PropagationFlags.None, AccessControlType.Allow));
                Directory.CreateDirectory(path, security);
                ValidateDirectory(path, executable);
                string markerPath = Path.Combine(path, Marker);
                using (var marker = File.Open(markerPath, FileMode.CreateNew, FileAccess.Write)) { }
                SetInstallerFileOwner(markerPath);
            }
            else
            {
                ValidateDirectory(path, executable);
                if (!File.Exists(Path.Combine(path, Marker)))
                    throw new IOException("An existing directory requires Windows administrator review: " + path);
            }
        }

        private static void ValidateDirectory(string path, bool executable)
        {
            RejectLink(path);
            var security = Directory.GetAccessControl(path);
            var owner = (SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier));
            if (owner != AdminSid && owner != SystemSid)
                throw new UnauthorizedAccessException("Unsafe directory owner: " + path);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            CheckAcl(security, users, executable, path);
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                RejectLink(entry);
                if (Directory.Exists(entry))
                    throw new IOException("Unexpected directory requires Windows administrator review: " + entry);
                var file = File.GetAccessControl(entry);
                var fileOwner = (SecurityIdentifier)file.GetOwner(typeof(SecurityIdentifier));
                using (var identity = WindowsIdentity.GetCurrent())
                    if (fileOwner != AdminSid && fileOwner != SystemSid && fileOwner != identity.User)
                        throw new UnauthorizedAccessException("Unsafe file owner: " + entry);
                CheckAcl(file, users, executable, entry);
            }
        }

        private static void SetInstallerFileOwner(string path)
        {
            var acl = File.GetAccessControl(path);
            acl.SetOwner(AdminSid);
            File.SetAccessControl(path, acl);
        }

        private static void CheckAcl(FileSystemSecurity security, SecurityIdentifier users, bool executable, string path)
        {
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (sid == AdminSid || sid == SystemSid) continue;
                if (executable && sid == users && (rule.FileSystemRights &
                    ~(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)) == 0) continue;
                throw new UnauthorizedAccessException("Unexpected access rule on " + path);
            }
        }

        private static void RejectLink(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing to use a reparse point: " + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private static string FindServicePath()
        {
            using (var query = new ManagementObjectSearcher("SELECT PathName FROM Win32_Service WHERE Name='" + Guardian.Name + "'"))
            using (var values = query.Get())
                foreach (ManagementObject value in values)
                    using (value) return value["PathName"] as string;
            return null;
        }

        private static void CreateShortcut()
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object link = null;
            try
            {
                link = ((dynamic)shell).CreateShortcut(Shortcut);
                ((dynamic)link).TargetPath = Path.Combine(Folder, "MinecraftGuardian.Admin.exe");
                ((dynamic)link).WorkingDirectory = Folder;
                ((dynamic)link).Description = "Minecraft Time Guardian administrator dashboard";
                ((dynamic)link).Save();
            }
            finally
            {
                if (link != null) Marshal.FinalReleaseComObject(link);
                Marshal.FinalReleaseComObject(shell);
            }
        }

        private static void ConfigureNotifications(bool present)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(RunKey, writable: true))
            {
                if (key == null) throw new InvalidOperationException("Windows startup registration is unavailable.");
                if (present) key.SetValue(RunValue, "\"" + Path.Combine(Folder, "MinecraftGuardian.Notifications.exe") + "\"");
                else key.DeleteValue(RunValue, false);
            }
        }

        private static void Uninstall()
        {
            string service = Path.Combine(Folder, "MinecraftGuardian.Service.exe");
            string registered = FindServicePath();
            if (registered != null && !string.Equals(registered.Trim('"'), service, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The registered service path differs from the Guardian installation directory.");
            if (Directory.Exists(Folder))
            {
                ValidateDirectory(Folder, true);
                if (!File.Exists(Path.Combine(Folder, Marker)))
                    throw new IOException("The installation directory lacks the Guardian installer marker.");
            }
            if (registered != null)
            {
                using (var controller = new ServiceController(Guardian.Name))
                {
                    if (controller.Status != ServiceControllerStatus.Stopped)
                    {
                        if (controller.Status != ServiceControllerStatus.StopPending) controller.Stop();
                        controller.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
                    }
                }
                Sc("delete " + Guardian.Name);
            }
            ConfigureNotifications(false);
            // Stop our own installed companion/dashboard before removing their binaries.
            foreach (string app in new[] { "MinecraftGuardian.Notifications", "MinecraftGuardian.Admin" })
                foreach (var process in Process.GetProcessesByName(app))
                    using (process)
                    {
                        try
                        {
                            if (!string.Equals(process.MainModule.FileName, Path.Combine(Folder, app + ".exe"),
                                StringComparison.OrdinalIgnoreCase)) continue;
                            process.Kill();
                            process.WaitForExit(3000);
                        }
                        catch (InvalidOperationException) { }
                    }
            if (File.Exists(Shortcut)) File.Delete(Shortcut);
            if (Directory.Exists(Folder))
                foreach (string file in Binaries) File.Delete(Path.Combine(Folder, file));
            if (Directory.Exists(Folder) && Directory.GetFileSystemEntries(Folder).All(
                entry => string.Equals(Path.GetFileName(entry), Marker, StringComparison.OrdinalIgnoreCase)))
            {
                File.Delete(Path.Combine(Folder, Marker));
                Directory.Delete(Folder);
            }
            Console.WriteLine("Guardian uninstalled. Protected settings, logs and playtime were preserved.");
        }

        private static void Sc(string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments) { UseShellExecute = false }))
            {
                if (!process.WaitForExit(30000))
                    throw new System.TimeoutException("Windows Service Control timed out.");
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("Windows Service Control returned " + process.ExitCode + ".");
            }
        }
    }
}
