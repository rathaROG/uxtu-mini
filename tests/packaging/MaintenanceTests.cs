using System;
using System.IO;

namespace UxtuMini.Maintenance
{
    internal static class MaintenanceTests
    {
        private static int Main(string[] args)
        {
            if (args.Length != 0) return MiniProcessCases.StandIn(args);
            string root = Path.Combine(Path.GetTempPath(), "uxtu-mini-fixtures-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                int checks = MiniTaskCases.Run(Directory.CreateDirectory(Path.Combine(root, "tasks")).FullName);
                checks += MiniDataCases.Run(Directory.CreateDirectory(Path.Combine(root, "data")).FullName);
                checks += MaintenanceFailureCases.Run(Directory.CreateDirectory(Path.Combine(root, "failures")).FullName);
                checks += MiniUpgradeCases.Run(Directory.CreateDirectory(Path.Combine(root, "upgrade")).FullName);
                checks += MiniProcessCases.Run(Directory.CreateDirectory(Path.Combine(root, "process")).FullName);
                Console.WriteLine("PASS {0} offline installer maintenance checks", checks);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally
            {
                // Generated fixture directories only. Do not follow links even if a test failed.
                RemoveFixtures(root);
            }
        }

        private static void RemoveFixtures(string folder)
        {
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
                    RemoveFixtures(item.FullName);
                else item.Delete();
            }
            Directory.Delete(folder, false);
        }
    }
}
