using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;

namespace MultiExplorer.Tests;

public sealed class ArchiveOverwritePermissionsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractionPreservesExistingProtectedPermissions(bool overwrite)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ArchivePermissions.").FullName;
        try
        {
            string archive = Path.Combine(root, "source.zip");
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("private.txt").Open());
                writer.Write("replacement");
            }
            string output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            string target = Path.Combine(output, "private.txt");
            await File.WriteAllTextAsync(target, "original");
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(target).SetAccessControl(security);
            string before = new FileInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);

            ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, default);
            ArchiveExtractionResult result = await catalog.ExtractAsync(output, "", null, overwrite, null, default);

            FileSecurity after = new FileInfo(target).GetAccessControl();
            Assert.True(after.AreAccessRulesProtected);
            Assert.Equal(before, after.GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            Assert.Equal(overwrite ? "replacement" : "original", await File.ReadAllTextAsync(target));
            Assert.Equal(overwrite ? 1 : 0, result.Extracted);
            Assert.Equal(overwrite ? 0 : 1, result.Skipped);
            Assert.Empty(Directory.GetFiles(output, ".multiexplorer-*"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
