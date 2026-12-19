using System.Runtime.InteropServices;
using System.Security.Principal;

namespace WindowAnchor.Services;

// 仅针对当前账户，使用普通交互权限。任务计划不可用时仍可使用原有的 Run 启动方式。
internal static class LoginTask
{
    private static string Sid
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!.Value;
        }
    }
    private static readonly string Name = "WindowAnchorLite-" + Sid;
    private const string Description = "WindowAnchor Lite · 登录时整理虚拟桌面";
    private const int Interactive = 3, Logon = 9, Execute = 0;

    private static dynamic Root()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service.GetFolder(@"\");
    }

    private static object? Find(object root)
    {
        try { return ((dynamic)root).GetTask(Name); }
        catch (COMException e) when (e.HResult == unchecked((int)0x80070002)) { return null; }
        catch (System.IO.FileNotFoundException) { return null; }
    }

    private static bool Ours(dynamic task)
    {
        dynamic definition = task.Definition;
        return definition.RegistrationInfo.Description == Description &&
            definition.Actions.Count == 1 && definition.Actions[1].Type == Execute &&
            definition.Actions[1].Arguments == "--login";
    }

    internal static bool Enabled(out bool missingFile)
    {
        missingFile = false;
        try
        {
            object? task = Find(Root());
            if (task == null || !Ours(task) || !(bool)((dynamic)task!).Enabled) return false;
            string path = ((dynamic)task!).Definition.Actions[1].Path;
            missingFile = !System.IO.File.Exists(path);
            return string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    internal static bool TryEnable(bool migration = false)
    {
        try
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
            service.Connect();
            dynamic root = service.GetFolder(@"\");
            object? old = Find(root);
            if (old != null && (!Ours(old) || (migration && !(bool)((dynamic)old!).Enabled))) return false;

            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = Description;
            task.Principal.UserId = Sid;
            task.Principal.LogonType = Interactive;
            task.Principal.RunLevel = 0;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT0S";
            task.Settings.MultipleInstances = 2;
            dynamic trigger = task.Triggers.Create(Logon);
            trigger.UserId = Sid;
            dynamic action = task.Actions.Create(Execute);
            action.Path = Environment.ProcessPath!;
            action.Arguments = "--login";
            root.RegisterTaskDefinition(Name, task, old == null ? 2 : 4, Sid, null, Interactive);
            return true;
        }
        catch (Exception) { return false; }
    }

    internal static void Remove()
    {
        dynamic root = Root();
        object? task = Find(root);
        if (task != null && Ours(task)) root.DeleteTask(Name, 0);
    }
}
