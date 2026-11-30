using System.Security.AccessControl;
using System.Security.Principal;

namespace MultiExplorer.Tests;

public sealed class FileCopySafetyTests
{
    [Fact]
    public async Task FailedAttributeRestorationRetainsTheReportedRecoveryFile()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.CopyRecovery.").FullName;
        string source = Path.Combine(root, "source.txt");
        string target = Path.Combine(root, "target.txt");
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var denied = new FileSystemAccessRule(identity.User!, FileSystemRights.WriteAttributes, AccessControlType.Deny);
        try
        {
            await File.WriteAllTextAsync(source, "replacement");
            await File.WriteAllTextAsync(target, "original destination");
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(denied);
            new FileInfo(target).SetAccessControl(security);

            IOException error = await Assert.ThrowsAsync<IOException>(() => Task.Run(() =>
                NativeFileCopy.Copy(source, target, true, _ => { }, () => false)));

            Assert.IsType<UnauthorizedAccessException>(error.InnerException);
            string recovery = Assert.Single(Directory.GetFiles(root, "*.recovery"));
            Assert.Contains(recovery, error.Message);
            Assert.Equal("original destination", await File.ReadAllTextAsync(recovery));
            Assert.Equal("replacement", await File.ReadAllTextAsync(target));
            Assert.Equal("replacement", await File.ReadAllTextAsync(source));
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            foreach (string path in Directory.GetFiles(root))
            {
                FileSecurity security = new FileInfo(path).GetAccessControl();
                security.RemoveAccessRuleSpecific(denied);
                new FileInfo(path).SetAccessControl(security);
            }
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledReplacementPreservesOriginalDestination(bool streamless)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.CopySafety.").FullName;
        try
        {
            string source = Path.Combine(root, "source.bin");
            string target = Path.Combine(root, "target.bin");
            await File.WriteAllBytesAsync(source, new byte[4 * 1024 * 1024]);
            await File.WriteAllTextAsync(target, "original destination");
            int checks = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() =>
            {
                if (streamless) StreamlessFileCopy.Copy(source, target, true, _ => { }, () => ++checks >= 3);
                else NativeFileCopy.Copy(source, target, true, _ => { }, () => ++checks >= 3);
            }));
            Assert.Equal("original destination", await File.ReadAllTextAsync(target));
            Assert.Equal(4 * 1024 * 1024, new FileInfo(source).Length);
            Assert.Empty(Directory.GetFiles(root, ".multiexplorer-copy-*"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeReplacementPreservesProtectedDestinationPermissions(bool readOnlySource)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.CopyPermissions.").FullName;
        string source = Path.Combine(root, "source.txt");
        string target = Path.Combine(root, "target.txt");
        try
        {
            await File.WriteAllTextAsync(source, "replacement");
            await File.WriteAllTextAsync(target, "original");
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(identity.User!,
                FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(target).SetAccessControl(security);
            string before = new FileInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            if (readOnlySource) File.SetAttributes(source, FileAttributes.ReadOnly);

            await Task.Run(() => NativeFileCopy.Copy(source, target, true, _ => { }, () => false));

            FileSecurity after = new FileInfo(target).GetAccessControl();
            Assert.True(after.AreAccessRulesProtected);
            Assert.Equal(before, after.GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            Assert.Equal("replacement", await File.ReadAllTextAsync(target));
            Assert.Equal(readOnlySource, File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly));
            Assert.Empty(Directory.GetFiles(root, ".multiexplorer-copy-*"));
        }
        finally
        {
            if (File.Exists(source)) File.SetAttributes(source, FileAttributes.Normal);
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }
}
