using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Xml.Linq;

namespace Snipium.Platform.Windows;

/// <summary>
/// Running Snipium as administrator, for people who use it with programs that run that way:
/// Windows keeps the keyboard from a normal program while one of those is in front.
/// <para>
/// A scheduled task with no schedule does it. Setting the task up takes administrator rights
/// once; after that the user may run it without being asked, so a normal start (at sign-in, from
/// the Start menu) hands over to it. The task is readable, runnable and deletable by the user but
/// not editable, so nothing can quietly point it at another program.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public static class ElevatedStart
{
    /// <summary>The argument that asks a copy running as administrator to set this up.</summary>
    public const string SetUpArgument = "--set-up-administrator-start";

    private const int WrongAccount = 3;
    private const int ERROR_CANCELLED = 1223;

    private const int TASK_CREATE_OR_UPDATE = 6;
    private const int TASK_LOGON_INTERACTIVE_TOKEN = 3;

    public static bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    private static string UserSid => WindowsIdentity.GetCurrent().User!.Value;

    /// <summary>One task per user, so two people on one PC don't replace each other's.</summary>
    private static string TaskName => "Snipium as administrator " + UserSid;

    /// <summary>Asks Windows for administrator rights and sets the task up. Returns what went
    /// wrong, or null when it worked. Waits for the user's answer, so not for the UI thread.</summary>
    public static string? SetUp(string executable)
    {
        if (IsElevated) return Register(executable) ? null : Failed;
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
            start.ArgumentList.Add(SetUpArgument);
            start.ArgumentList.Add(UserSid);
            using var process = Process.Start(start);
            if (process is null) return Failed;
            process.WaitForExit();
            return process.ExitCode switch
            {
                0 => null,
                WrongAccount => "Your own Windows account needs to be an administrator for this.",
                _ => Failed,
            };
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ERROR_CANCELLED)
        {
            return "Windows wasn't given permission.";
        }
        catch (Win32Exception)
        {
            return Failed;
        }
    }

    private const string Failed = "Windows didn't let Snipium set this up.";

    /// <summary>What <see cref="SetUp"/> starts as administrator; returns the exit code.</summary>
    public static int RunSetUp(string userSid, string executable)
    {
        // Someone else's password at the prompt would make a task for that person instead.
        if (userSid != UserSid) return WrongAccount;
        return IsElevated && Register(executable) ? 0 : 1;
    }

    private static bool Register(string executable)
    {
        try
        {
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            var xml = new XElement(ns + "Task", new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Description", "Starts Snipium as administrator. Managed in Snipium's Settings.")),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal", new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", UserSid),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "Parallel"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    // Tasks run below normal priority unless told otherwise.
                    new XElement(ns + "Priority", "5")),
                new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", $"\"{executable}\""),
                        new XElement(ns + "Arguments", "--tray")))).ToString();
            // Full control for administrators and the system; read, run and delete for the user.
            var access = $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFXSD;;;{UserSid})";
            Folder().RegisterTask(TaskName, xml, TASK_CREATE_OR_UPDATE, null, null, TASK_LOGON_INTERACTIVE_TOKEN, access);
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceError($"Snipium could not register its task: {e}");
            return false;
        }
    }

    /// <summary>Whether the task is there and starts this copy of Snipium.</summary>
    public static bool IsSetUpFor(string executable)
    {
        try
        {
            var task = XElement.Parse((string)Folder().GetTask(TaskName).Xml);
            var command = task.Descendants().FirstOrDefault(e => e.Name.LocalName == "Command")?.Value.Trim('"');
            return string.Equals(command, executable, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false; // No task, or the Task Scheduler is off.
        }
    }

    /// <summary>Starts Snipium as administrator through the task, without a prompt.</summary>
    public static bool TryRun()
    {
        try
        {
            Folder().GetTask(TaskName).Run(null);
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceError($"Snipium could not run its task: {e}");
            return false;
        }
    }

    public static void Remove()
    {
        try
        {
            Folder().DeleteTask(TaskName, 0);
        }
        catch (Exception)
        {
            // It wasn't there.
        }
    }

    private static dynamic Folder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service.GetFolder("\\");
    }
}
