using System;
using System.IO;
using System.Security.Principal;

namespace UxtuMini.Maintenance
{
    // Embedded, fixed-command MSI action and companion to the ZIP scripts.
    // No installation path, task name or cleanup target comes from a property.
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    if (!Environment.Is64BitProcess || !(identity.IsSystem ||
                        new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))) return 5;
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (args.Length != 1 || string.IsNullOrEmpty(programs) || !ZipUpgrade.Exists(programs)) return 87;
                var zip = new ZipUpgrade(programs, ZipUpgrade.VerifyOwner, MiniProcess.Stop);
                string installed = Path.Combine(programs, "UXTU Mini");
                switch (args[0])
                {
                    case "prepare": zip.Prepare(); break;
                    case "rollback": zip.Rollback(); break;
                    case "finish": zip.Finish(); break;
                    case "stop":
                        if (ZipUpgrade.Exists(installed)) MiniProcess.Stop(installed);
                        break;
                    case "cleanup":
                        MiniProcess.Stop(installed);
                        MiniProcess.WhileIdle(delegate
                        {
                            MiniTasks.Clear();
                            MiniData.Clear();
                        });
                        break;
                    default: return 87;
                }
                return 0;
            }
            catch (Exception ex)
            {
                return MaintenanceFailure.Report(args.Length == 1 ? args[0] : null, ex, MaintenanceFailure.WriteEvent);
            }
        }
    }
}
