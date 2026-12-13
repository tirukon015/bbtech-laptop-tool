using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BBTech.Core.Security
{
    /// <summary>
    /// A new folder for programs this app is about to start. When the app runs as administrator, a program in %TEMP% could be
    /// put there or replaced by anything running under the same Windows account. The folder is then made under Windows\Temp, where
    /// other programs cannot rename it, and only administrators may open it. Windows only.
    /// </summary>
    public static class PrivateFolder
    {
        public const string Prefix = "BBTechLaptopTool-";

        private static string Parent(bool elevated) => elevated ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") : Path.GetTempPath();

        public static string Create(bool elevated)
        {
            string path = Path.Combine(Parent(elevated), Prefix + Guid.NewGuid().ToString("N"));
            if (elevated) Directory.CreateDirectory(path, AdministratorsOnly());   // created with the permissions, never without them for a moment
            else Directory.CreateDirectory(path);
            return path;
        }

        private static DirectorySecurity AdministratorsOnly()
        {
            var s = new DirectorySecurity();
            s.SetAccessRuleProtection(true, false);   // nothing inherited from Windows\Temp
            foreach (var who in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            return s;
        }

        /// <summary>Removes folders that a crashed run left behind.</summary>
        public static void RemoveOld(bool elevated, DateTime olderThanUtc)
        {
            try
            {
                foreach (var d in new DirectoryInfo(Parent(elevated)).GetDirectories(Prefix + "*"))
                    if (d.CreationTimeUtc < olderThanUtc)
                        try { d.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
