using System.Text;
using System.Xml.Linq;

namespace MultiExplorer.Tests;

public class StartupManagerTests
{
    private const string ExecutablePath = @"C:\Program Files\MultiExplorer\MultiExplorer.exe";
    private const string UserId = "S-1-5-21-1000";
    private const string UserAccountName = @"DOMAIN\test-user";
    private static readonly XNamespace TaskNamespace =
        "http://schemas.microsoft.com/windows/2004/02/mit/task";

    // Task Scheduler exports default-valued properties by omitting them, and
    // can return an account name for the trigger while using a SID for the principal.
    private const string ExportedTask = """
        <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Existing task</Description></RegistrationInfo>
          <Principals>
            <Principal id="CurrentUser">
              <UserId>S-1-5-21-1000</UserId><LogonType>InteractiveToken</LogonType>
            </Principal>
          </Principals>
          <Settings>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <Priority>4</Priority><StartWhenAvailable>true</StartWhenAvailable>
            <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
            <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>
          </Settings>
          <Triggers><LogonTrigger><UserId>DOMAIN\test-user</UserId></LogonTrigger></Triggers>
          <Actions Context="CurrentUser">
            <Exec>
              <Command>C:\Program Files\MultiExplorer\MultiExplorer.exe</Command>
              <Arguments>--startup</Arguments>
              <WorkingDirectory>C:\Program Files\MultiExplorer</WorkingDirectory>
            </Exec>
          </Actions>
        </Task>
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnsureScheduledTaskAsync_ReusesCorrectTaskWithoutWritePermission(bool exported)
    {
        int calls = 0;
        await StartupManager.EnsureScheduledTaskAsync(
            ExecutablePath, UserId, UserAccountName, (arguments, _) =>
            {
                calls++;
                if (arguments[0] != "/Query")
                    return Task.FromResult(new StartupManager.TaskSchedulerCommandResult(
                        unchecked((int)0x80070005), "", "ERROR: Access is denied."));

                Assert.Equal(new[] { "/Query", "/TN", StartupManager.TaskName, "/XML", "/HRESULT" }, arguments);
                return Task.FromResult(new StartupManager.TaskSchedulerCommandResult(
                    0, exported ? ExportedTask : StartupManager.BuildTaskDefinition(ExecutablePath, UserId), ""));
            });

        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("Command", @"C:\Old\MultiExplorer.exe")]
    [InlineData("Arguments", "")]
    [InlineData("WorkingDirectory", @"C:\Old")]
    [InlineData("LogonType", "Password")]
    [InlineData("RunLevel", "HighestAvailable")]
    [InlineData("Enabled", "false")]
    [InlineData("Priority", "7")]
    [InlineData("ExecutionTimeLimit", "PT72H")]
    [InlineData("DisallowStartIfOnBatteries", "true")]
    [InlineData("StopIfGoingOnBatteries", "true")]
    [InlineData("AllowHardTerminate", "false")]
    [InlineData("StartWhenAvailable", "false")]
    [InlineData("RunOnlyIfNetworkAvailable", "true")]
    [InlineData("AllowStartOnDemand", "false")]
    [InlineData("Hidden", "true")]
    [InlineData("RunOnlyIfIdle", "true")]
    [InlineData("WakeToRun", "true")]
    [InlineData("StopOnIdleEnd", "true")]
    [InlineData("RestartOnIdle", "true")]
    public void TaskDefinitionMatches_DetectsChangedRegistration(string element, string value)
    {
        XDocument task = XDocument.Parse(StartupManager.BuildTaskDefinition(ExecutablePath, UserId));
        // Enabled appears in both the trigger and settings. Neither may be disabled.
        foreach (XElement matching in task.Descendants(TaskNamespace + element))
            matching.Value = value;

        Assert.False(StartupManager.TaskDefinitionMatches(task.ToString(), ExecutablePath, UserId, UserAccountName));
    }

    [Theory]
    [InlineData("LogonTrigger")]
    [InlineData("Principal")]
    public void TaskDefinitionMatches_RequiresCurrentUser(string parent)
    {
        XDocument task = XDocument.Parse(ExportedTask);
        task.Descendants(TaskNamespace + parent).Single().Element(TaskNamespace + "UserId")!.Value = "OTHER\\test-user";

        Assert.False(StartupManager.TaskDefinitionMatches(task.ToString(), ExecutablePath, UserId, UserAccountName));
    }

    [Theory]
    [InlineData("Delay", "PT30S")]
    [InlineData("StartBoundary", "2099-01-01T00:00:00")]
    [InlineData("EndBoundary", "2000-01-01T00:00:00")]
    [InlineData("Repetition", "")]
    [InlineData("Enabled", "false")]
    public void TaskDefinitionMatches_RejectsRestrictedLogonTriggers(string element, string value)
    {
        XDocument task = XDocument.Parse(ExportedTask);
        task.Descendants(TaskNamespace + "LogonTrigger").Single().Add(new XElement(TaskNamespace + element, value));

        Assert.False(StartupManager.TaskDefinitionMatches(task.ToString(), ExecutablePath, UserId, UserAccountName));
    }

    [Theory]
    [InlineData("Triggers", "TimeTrigger")]
    [InlineData("Actions", "Exec")]
    [InlineData("Principals", "Principal")]
    public void TaskDefinitionMatches_RejectsAdditionalTriggersActionsAndPrincipals(string parent, string child)
    {
        XDocument task = XDocument.Parse(ExportedTask);
        task.Root!.Element(TaskNamespace + parent)!.Add(new XElement(TaskNamespace + child));

        Assert.False(StartupManager.TaskDefinitionMatches(task.ToString(), ExecutablePath, UserId, UserAccountName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<Task")]
    [InlineData("<Task />")]
    public void TaskDefinitionMatches_RejectsUnreadableOrMissingDefinitions(string definition)
    {
        Assert.False(StartupManager.TaskDefinitionMatches(definition, ExecutablePath, UserId, UserAccountName));
    }

    [Fact]
    public void TaskDefinitionMatches_AcceptsCaseInsensitivePathsAndBooleanSchemaValues()
    {
        XDocument task = XDocument.Parse(ExportedTask);
        task.Descendants(TaskNamespace + "DisallowStartIfOnBatteries").Single().Value = "0";
        task.Descendants(TaskNamespace + "StartWhenAvailable").Single().Value = "1";
        task.Descendants(TaskNamespace + "LogonTrigger").Single().Add(new XElement(TaskNamespace + "Delay", "PT0S"));

        Assert.True(StartupManager.TaskDefinitionMatches(task.ToString(), ExecutablePath.ToUpperInvariant(), UserId, UserAccountName));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070002))]
    [InlineData(unchecked((int)0x80070003))]
    [InlineData(0)]
    public async Task EnsureScheduledTaskAsync_CreatesMissingOrUpdatesChangedTask(int queryExitCode)
    {
        int calls = 0;
        string? temporaryFile = null;
        using var cancellation = new CancellationTokenSource();
        await StartupManager.EnsureScheduledTaskAsync(
            ExecutablePath, UserId, UserAccountName, async (arguments, token) =>
            {
                Assert.Equal(cancellation.Token, token);
                calls++;
                if (arguments[0] == "/Query")
                    return new(queryExitCode, ExportedTask.Replace("--startup", "--other", StringComparison.Ordinal), "");

                Assert.Equal("/Create", arguments[0]);
                Assert.Equal(StartupManager.TaskName, arguments[2]);
                Assert.Contains("/F", arguments);
                temporaryFile = arguments[4];
                byte[] bytes = await File.ReadAllBytesAsync(temporaryFile, token);
                Assert.True(bytes.AsSpan().StartsWith(Encoding.Unicode.GetPreamble()));
                Assert.Equal(StartupManager.BuildTaskDefinition(ExecutablePath, UserId),
                    await File.ReadAllTextAsync(temporaryFile, token));
                return new(0, "", "");
            }, cancellation.Token);

        Assert.Equal(2, calls);
        Assert.NotNull(temporaryFile);
        Assert.False(Directory.Exists(Path.GetDirectoryName(temporaryFile)));
    }

    [Fact]
    public async Task EnsureScheduledTaskAsync_DoesNotHideQueryAccessDenied()
    {
        int calls = 0;
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartupManager.EnsureScheduledTaskAsync(ExecutablePath, UserId, UserAccountName, (_, _) =>
            {
                calls++;
                return Task.FromResult(new StartupManager.TaskSchedulerCommandResult(
                    unchecked((int)0x80070005), "", "ERROR: Access is denied."));
            }));

        Assert.Equal(1, calls);
        Assert.Contains("inspect the Windows logon task (0x80070005)", error.Message);
    }

    [Fact]
    public async Task EnsureScheduledTaskAsync_DoesNotHideDeniedUpdatesAndCleansTemporaryDefinition()
    {
        string? temporaryFile = null;
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartupManager.EnsureScheduledTaskAsync(ExecutablePath, UserId, UserAccountName, (arguments, _) =>
            {
                if (arguments[0] == "/Query")
                    return Task.FromResult(new StartupManager.TaskSchedulerCommandResult(
                        0, ExportedTask.Replace("--startup", "--other", StringComparison.Ordinal), ""));

                temporaryFile = arguments[4];
                return Task.FromResult(new StartupManager.TaskSchedulerCommandResult(
                    unchecked((int)0x80070005), "", "ERROR: Access is denied."));
            }));

        Assert.Contains("create the Windows logon task (0x80070005)", error.Message);
        Assert.NotNull(temporaryFile);
        Assert.False(Directory.Exists(Path.GetDirectoryName(temporaryFile)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnsureScheduledTaskAsync_PropagatesCancellationAndCleansTemporaryDefinition(bool duringCreate)
    {
        using var cancellation = new CancellationTokenSource();
        if (!duringCreate)
            cancellation.Cancel();

        int calls = 0;
        string? temporaryFile = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StartupManager.EnsureScheduledTaskAsync(ExecutablePath, UserId, UserAccountName, (arguments, token) =>
            {
                calls++;
                if (arguments[0] == "/Query")
                    return Task.FromResult(new StartupManager.TaskSchedulerCommandResult(
                        unchecked((int)0x80070002), "", ""));

                temporaryFile = arguments[4];
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The cancelled command continued.");
            }, cancellation.Token));

        Assert.Equal(duringCreate ? 2 : 0, calls);
        if (duringCreate)
        {
            Assert.NotNull(temporaryFile);
            Assert.False(Directory.Exists(Path.GetDirectoryName(temporaryFile)));
        }
    }

    [Fact]
    public void BuildTaskDefinition_CreatesImmediateCurrentUserLogonTask()
    {
        const string executablePath =
            @"C:\Program Files\MultiExplorer\MultiExplorer.exe";
        const string userId = "S-1-5-21-1000";

        string xml = StartupManager.BuildTaskDefinition(executablePath, userId);
        var document = System.Xml.Linq.XDocument.Parse(xml);
        System.Xml.Linq.XNamespace ns =
            "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal(userId,
            document.Descendants(ns + "LogonTrigger")
                .Single().Element(ns + "UserId")?.Value);
        Assert.Null(document.Descendants(ns + "Delay").SingleOrDefault());
        Assert.Equal("InteractiveToken",
            document.Descendants(ns + "LogonType").Single().Value);
        Assert.Equal("LeastPrivilege",
            document.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("4",
            document.Descendants(ns + "Priority").Single().Value);
        Assert.Equal(executablePath,
            document.Descendants(ns + "Command").Single().Value);
        Assert.Equal("--startup",
            document.Descendants(ns + "Arguments").Single().Value);
    }

    [Theory]
    [InlineData("--startup", true)]
    [InlineData("--STARTUP", true)]
    [InlineData("--theme=dark", false)]
    public void IsStartupLaunch_RecognizesOnlyStartupArgument(string argument, bool expected)
    {
        Assert.Equal(expected, Program.IsStartupLaunch([argument]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MainWindowMutex_CanBeAcquiredWhileAReleasedObjectIsRetained(bool retainedObject)
    {
        string name = "Local\\MultiExplorer.Tests.MainWindow." + Guid.NewGuid().ToString("N");
        using Mutex? retained = retainedObject ? new Mutex(false, name) : null;
        await Task.Run(() =>
        {
            using var incoming = new Mutex(false, name);
            Assert.True(Program.TryAcquireMainWindowMutex(incoming));
            incoming.ReleaseMutex();
        });
    }

    [Fact]
    public async Task MainWindowMutex_RejectsAnotherThreadWhileTheMainWindowOwnsIt()
    {
        string name = "Local\\MultiExplorer.Tests.MainWindow." + Guid.NewGuid().ToString("N");
        await PanelInitialLoadingTests.RunOnStaAsync(async _ =>
        {
            using var owner = new Mutex(false, name);
            Assert.True(Program.TryAcquireMainWindowMutex(owner));
            try
            {
                Assert.False(await Task.Run(() =>
                {
                    using var incoming = new Mutex(false, name);
                    bool acquired = Program.TryAcquireMainWindowMutex(incoming);
                    if (acquired) incoming.ReleaseMutex();
                    return acquired;
                }));
            }
            finally { owner.ReleaseMutex(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IdentityRelaunch_RespectsExplicitOptOut(bool optOut)
    {
        string[] args = optOut ? ["--no-identity-relaunch"] : [];
#if DEBUG
        Assert.False(Program.ShouldRelaunchWithIdentity(args));
        Assert.Equal("MultiExplorer.SingleInstance.Debug.v1",
            Program.SingleInstanceMutexName);
#else
        Assert.Equal(!optOut, Program.ShouldRelaunchWithIdentity(args));
        Assert.Equal("MultiExplorer.SingleInstance.v1",
            Program.SingleInstanceMutexName);
#endif
    }

    [Fact]
    public void BuildTaskDefinition_RejectsEmptyInputs()
    {
        Assert.Throws<ArgumentException>(() =>
            StartupManager.BuildTaskDefinition("", "S-1-5-21-1000"));
        Assert.Throws<ArgumentException>(() =>
            StartupManager.BuildTaskDefinition(@"C:\MultiExplorer.exe", ""));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070002), true)]
    [InlineData(unchecked((int)0x80070003), true)]
    [InlineData(unchecked((int)0x80070005), false)]
    [InlineData(0, false)]
    public void IsTaskNotFoundExitCode_RecognizesWindowsNotFoundErrors(
        int exitCode, bool expected)
    {
        Assert.Equal(expected,
            StartupManager.IsTaskNotFoundExitCode(exitCode));
    }
}
