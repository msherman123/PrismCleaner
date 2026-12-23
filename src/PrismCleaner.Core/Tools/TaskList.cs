using System.Runtime.InteropServices;

namespace PrismCleaner.Core.Tools;

public interface ITaskList
{
    /// <summary>Every scheduled task this account may see, with its full definition.</summary>
    List<(string Path, string Xml)> Read();
    void Delete(string path);
    void Create(string path, string xml);
}

/// <summary>Scheduled tasks through Windows' own task service. Their files can only be listed by administrators.</summary>
public sealed class WindowsTasks : ITaskList
{
    static dynamic Connect() { dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!; s.Connect(); return s; }

    public List<(string, string)> Read()
    {
        var list = new List<(string, string)>();
        try
        {
            var pending = new Stack<dynamic>(); pending.Push(Connect().GetFolder("\\"));
            while (pending.TryPop(out var folder))
                try
                {
                    foreach (var t in folder.GetTasks(1)) try { list.Add(((string)t.Path, (string)t.Xml)); } catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { }
                    foreach (var f in folder.GetFolders(0)) pending.Push(f);
                }
                catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { }
        }
        catch (COMException) { }
        return list;
    }

    public void Delete(string path) => Do(s => s.GetFolder("\\").DeleteTask(path, 0));
    public void Create(string path, string xml) => Do(s => s.GetFolder("\\").RegisterTask(path, xml, 6, null, null, 0, null));
    static void Do(Action<dynamic> act) { try { act(Connect()); } catch (COMException e) { throw new IOException("Windows could not change that scheduled task. " + e.Message); } }
}

/// <summary>Tasks as plain files in one folder, for tests.</summary>
public sealed class FolderTasks(string folder) : ITaskList
{
    public List<(string, string)> Read() => Directory.Exists(folder) ? Directory.GetFiles(folder).Select(f => ("\\" + Path.GetFileName(f), File.ReadAllText(f))).ToList() : [];
    public void Delete(string path) => File.Delete(Path.Combine(folder, path.TrimStart('\\')));
    public void Create(string path, string xml) => File.WriteAllText(Path.Combine(folder, path.TrimStart('\\')), xml);
}
