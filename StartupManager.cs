using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>Maintains the current user's Windows sign-in launch registration.</summary>
internal static class StartupManager
{
    internal const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "MultiExplorer";
    internal const string TaskName = @"\MultiExplorer Start with Windows";

    private const int FileNotFoundHResult = unchecked((int)0x80070002);
    private const int PathNotFoundHResult = unchecked((int)0x80070003);
    private static readonly SemaphoreSlim RegistrationGate = new(1, 1);

    internal static string BuildTaskDefinition(string executablePath, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string fullExecutablePath = Path.GetFullPath(executablePath);
        string workingDirectory = Path.GetDirectoryName(fullExecutablePath)
            ?? throw new ArgumentException(
                "The executable path must have a parent directory.",
                nameof(executablePath));
        XNamespace taskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        var definition = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(taskNamespace + "Task",
                new XAttribute("version", "1.4"),
                new XElement(taskNamespace + "RegistrationInfo",
                    new XElement(taskNamespace + "Description",
                        "Starts MultiExplorer promptly when this user signs in."),
                    new XElement(taskNamespace + "URI", TaskName)),
                new XElement(taskNamespace + "Triggers",
                    new XElement(taskNamespace + "LogonTrigger",
                        new XElement(taskNamespace + "Enabled", true),
                        new XElement(taskNamespace + "UserId", userId))),
                new XElement(taskNamespace + "Principals",
                    new XElement(taskNamespace + "Principal",
                        new XAttribute("id", "CurrentUser"),
                        new XElement(taskNamespace + "UserId", userId),
                        new XElement(taskNamespace + "LogonType", "InteractiveToken"),
                        new XElement(taskNamespace + "RunLevel", "LeastPrivilege"))),
                new XElement(taskNamespace + "Settings",
                    new XElement(taskNamespace + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(taskNamespace + "DisallowStartIfOnBatteries", false),
                    new XElement(taskNamespace + "StopIfGoingOnBatteries", false),
                    new XElement(taskNamespace + "AllowHardTerminate", true),
                    new XElement(taskNamespace + "StartWhenAvailable", true),
                    new XElement(taskNamespace + "RunOnlyIfNetworkAvailable", false),
                    new XElement(taskNamespace + "IdleSettings",
                        new XElement(taskNamespace + "StopOnIdleEnd", false),
                        new XElement(taskNamespace + "RestartOnIdle", false)),
                    new XElement(taskNamespace + "AllowStartOnDemand", true),
                    new XElement(taskNamespace + "Enabled", true),
                    new XElement(taskNamespace + "Hidden", false),
                    new XElement(taskNamespace + "RunOnlyIfIdle", false),
                    new XElement(taskNamespace + "WakeToRun", false),
                    new XElement(taskNamespace + "ExecutionTimeLimit", "PT0S"),
                    // Task Scheduler uses 0 as highest and 10 as idle. Four keeps
                    // sign-in initialization responsive without using high priority.
                    new XElement(taskNamespace + "Priority", 4)),
                new XElement(taskNamespace + "Actions",
                    new XAttribute("Context", "CurrentUser"),
                    new XElement(taskNamespace + "Exec",
                        new XElement(taskNamespace + "Command", fullExecutablePath),
                        new XElement(taskNamespace + "Arguments", "--startup"),
                        new XElement(taskNamespace + "WorkingDirectory", workingDirectory)))));

        return definition.ToString();
    }

    internal static async Task<(bool Success, Exception? Error)> TrySetEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        await RegistrationGate.WaitAsync(cancellationToken);
        try
        {
            // schtasks.exe starts synchronously before its first async wait.
            // Run registration work off the form thread, after acquiring the
            // gate so a later setting change cannot be overtaken by startup.
            await Task.Run(async () =>
            {
                if (enabled)
                {
                    await CreateScheduledTaskAsync(
                        Application.ExecutablePath, cancellationToken);
                    DeleteLegacyRunRegistration(throwOnFailure: false);
                }
                else
                {
                    await DeleteScheduledTaskAsync(cancellationToken);
                    DeleteLegacyRunRegistration(throwOnFailure: true);
                }
            }, cancellationToken);

            return (true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, ex);
        }
        finally
        {
            RegistrationGate.Release();
        }
    }

    private static async Task CreateScheduledTaskAsync(
        string executablePath,
        CancellationToken cancellationToken)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string userId = identity.User?.Value
            ?? throw new InvalidOperationException(
                "Windows could not determine the current user's security identifier.");

        await EnsureScheduledTaskAsync(
            executablePath, userId, identity.Name, RunTaskSchedulerAsync, cancellationToken);
    }

    internal static async Task EnsureScheduledTaskAsync(
        string executablePath,
        string userId,
        string userAccountName,
        Func<IReadOnlyList<string>, CancellationToken, Task<TaskSchedulerCommandResult>> runTaskSchedulerAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userAccountName);
        ArgumentNullException.ThrowIfNull(runTaskSchedulerAsync);
        cancellationToken.ThrowIfCancellationRequested();

        TaskSchedulerCommandResult queryResult = await runTaskSchedulerAsync(
            ["/Query", "/TN", TaskName, "/XML", "/HRESULT"], cancellationToken);
        if (queryResult.ExitCode == 0)
        {
            // An elevated creator can leave the interactive user with read-only
            // access. Reusing a correct task needs no write permission and avoids
            // rewriting the same registration on every application launch.
            if (TaskDefinitionMatches(
                    queryResult.StandardOutput, executablePath, userId, userAccountName))
                return;
        }
        else if (!IsTaskNotFoundExitCode(queryResult.ExitCode))
        {
            ThrowIfTaskSchedulerFailed(queryResult, "inspect the Windows logon task");
        }

        cancellationToken.ThrowIfCancellationRequested();
        string taskDefinition = BuildTaskDefinition(executablePath, userId);
        string temporaryDirectory = Directory.CreateTempSubdirectory("MultiExplorer.Startup.").FullName;
        string temporaryPath = Path.Combine(temporaryDirectory, "task.xml");

        try
        {
            await File.WriteAllTextAsync(
                temporaryPath,
                taskDefinition,
                // schtasks.exe consumes task-definition files through the
                // Task Scheduler 2.0 XML loader, which requires a Unicode BOM.
                Encoding.Unicode,
                cancellationToken);

            TaskSchedulerCommandResult result = await runTaskSchedulerAsync(
                ["/Create", "/TN", TaskName, "/XML", temporaryPath, "/F", "/HRESULT"],
                cancellationToken);
            ThrowIfTaskSchedulerFailed(result, "create the Windows logon task");
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
                Directory.Delete(temporaryDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Debug(ex, nameof(CreateScheduledTaskAsync),
                    "Could not delete the temporary startup-task definition.");
            }
        }
    }

    internal static bool TaskDefinitionMatches(
        string taskDefinition,
        string executablePath,
        string userId,
        string userAccountName)
    {
        ArgumentNullException.ThrowIfNull(taskDefinition);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userAccountName);

        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement? task;
        try
        {
            task = XDocument.Parse(taskDefinition).Root;
        }
        catch (XmlException ex)
        {
            AppLog.Debug(ex, nameof(TaskDefinitionMatches),
                "The existing startup-task definition could not be read.");
            return false;
        }

        if (task?.Name != ns + "Task")
            return false;

        XElement? trigger = GetOnlyChild(task.Element(ns + "Triggers"), ns + "LogonTrigger");
        XElement? principal = GetOnlyChild(task.Element(ns + "Principals"), ns + "Principal");
        XElement? actions = task.Element(ns + "Actions");
        XElement? action = GetOnlyChild(actions, ns + "Exec");
        if (trigger is null || principal is null || action is null
            || !IsCurrentUser(trigger.Element(ns + "UserId")?.Value)
            || !IsCurrentUser(principal.Element(ns + "UserId")?.Value)
            || principal.Element(ns + "LogonType")?.Value != "InteractiveToken"
            || (principal.Element(ns + "RunLevel")?.Value ?? "LeastPrivilege") != "LeastPrivilege"
            || !MatchesValue(trigger, ns + "Enabled", "true", "true")
            || (trigger.Element(ns + "Delay")?.Value is { Length: > 0 } delay && delay != "PT0S")
            || trigger.Element(ns + "Repetition") is not null
            || trigger.Element(ns + "StartBoundary") is not null
            || trigger.Element(ns + "EndBoundary") is not null
            || (actions?.Attribute("Context") is { } context
                && context.Value != principal.Attribute("id")?.Value)
            || !string.Equals(action.Element(ns + "Command")?.Value,
                Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase)
            || action.Element(ns + "Arguments")?.Value != "--startup"
            || !string.Equals(action.Element(ns + "WorkingDirectory")?.Value,
                Path.GetDirectoryName(Path.GetFullPath(executablePath)), StringComparison.OrdinalIgnoreCase))
            return false;

        XElement expectedSettings = XDocument.Parse(BuildTaskDefinition(executablePath, userId))
            .Root!.Element(ns + "Settings")!;
        return SettingsMatch(task.Element(ns + "Settings"), expectedSettings);

        bool IsCurrentUser(string? value) =>
            string.Equals(value, userId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, userAccountName, StringComparison.OrdinalIgnoreCase);
    }

    private static XElement? GetOnlyChild(XElement? parent, XName name)
    {
        XElement? child = parent?.Elements().FirstOrDefault();
        return child?.Name == name && !child.ElementsAfterSelf().Any() ? child : null;
    }

    private static bool SettingsMatch(XElement? actual, XElement expected) =>
        expected.Elements().All(element => element.HasElements
            ? SettingsMatch(actual?.Element(element.Name), element)
            : MatchesValue(actual, element.Name, element.Value, element.Name.LocalName switch
            {
                "MultipleInstancesPolicy" => "IgnoreNew",
                "Priority" => "7",
                "ExecutionTimeLimit" => "PT72H",
                "DisallowStartIfOnBatteries" or "StopIfGoingOnBatteries" or "AllowHardTerminate"
                    or "AllowStartOnDemand" or "Enabled" or "StopOnIdleEnd" => "true",
                _ => "false",
            }));

    private static bool MatchesValue(XElement? parent, XName name, string expected, string defaultValue)
    {
        string value = parent?.Element(name)?.Value ?? defaultValue;
        return value == expected || (expected, value) is ("true", "1") or ("false", "0");
    }

    private static async Task DeleteScheduledTaskAsync(
        CancellationToken cancellationToken)
    {
        TaskSchedulerCommandResult result = await RunTaskSchedulerAsync(
            ["/Delete", "/TN", TaskName, "/F", "/HRESULT"],
            cancellationToken);
        if (IsTaskNotFoundExitCode(result.ExitCode))
            return;

        ThrowIfTaskSchedulerFailed(result, "remove the Windows logon task");
    }

    internal static bool IsTaskNotFoundExitCode(int exitCode) =>
        exitCode is FileNotFoundHResult or PathNotFoundHResult;

    private static async Task<TaskSchedulerCommandResult> RunTaskSchedulerAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string schedulerPath = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = schedulerPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "Windows Task Scheduler could not be started.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                AppLog.Debug(ex, nameof(RunTaskSchedulerAsync),
                    "Could not stop the cancelled Task Scheduler command.");
            }
            throw;
        }

        return new TaskSchedulerCommandResult(
            process.ExitCode,
            (await standardOutput).Trim(),
            (await standardError).Trim());
    }

    private static void ThrowIfTaskSchedulerFailed(
        TaskSchedulerCommandResult result,
        string operation)
    {
        if (result.ExitCode == 0)
            return;

        string detail = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput
            : result.StandardError;
        string exitCode = $"0x{unchecked((uint)result.ExitCode).ToString("X8", CultureInfo.InvariantCulture)}";
        throw new InvalidOperationException(
            $"Windows could not {operation} ({exitCode})." +
            (string.IsNullOrWhiteSpace(detail) ? string.Empty : $" {detail}"));
    }

    private static void DeleteLegacyRunRegistration(bool throwOnFailure)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (!throwOnFailure)
        {
            // The scheduled task is already active and MultiExplorer remains
            // single-instance, so an undeletable legacy entry is harmless.
            AppLog.Debug(ex, nameof(DeleteLegacyRunRegistration),
                "Could not remove the previous Run-key startup entry.");
        }
    }

    internal sealed record TaskSchedulerCommandResult(
        int ExitCode,
        string StandardOutput,
        string StandardError);
}
