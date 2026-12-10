using System.Runtime.InteropServices;

namespace SvaraSaar.Audio;

/// <summary>One row of a process snapshot: name without ".exe", lower case.</summary>
public readonly record struct ProcessRow(uint ProcessId, uint ParentId, string Name);

/// <summary>
/// Parent/child view of running processes (Toolhelp snapshot, a few milliseconds). Call apps run audio
/// in helper processes (Teams in msedgewebview2, Chrome in its audio service), so SvaraSaar walks up to
/// the app itself and captures it with its whole process tree.
/// </summary>
public static partial class ProcessTree
{
    private const uint SnapProcess = 0x00000002;
    private static readonly nint InvalidHandle = -1;

    public static IReadOnlyDictionary<uint, ProcessRow> Snapshot()
    {
        var rows = new Dictionary<uint, ProcessRow>();
        var snap = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snap == InvalidHandle)
        {
            return rows;
        }

        try
        {
            unsafe
            {
                var entry = new ProcessEntry32W { Size = (uint)sizeof(ProcessEntry32W) };
                for (var ok = Process32FirstW(snap, &entry); ok; ok = Process32NextW(snap, &entry))
                {
                    var name = new string(entry.ExeFile);
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        name = name[..^4];
                    }

                    rows[entry.ProcessId] = new ProcessRow(entry.ProcessId, entry.ParentProcessId, name.ToLowerInvariant());
                }
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        return rows;
    }

    /// <summary>
    /// The top-most ancestor of <paramref name="processId"/> (itself included) whose name is a known call
    /// app, or null when the process does not belong to one. Walks at most six levels.
    /// </summary>
    public static ProcessRow? CallAppRoot(uint processId, IReadOnlyDictionary<uint, ProcessRow> table, IReadOnlyCollection<string> callApps)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(callApps);
        ProcessRow? root = null;
        var seen = new HashSet<uint>();
        var pid = processId;
        for (var depth = 0; depth < 6 && table.TryGetValue(pid, out var row) && seen.Add(pid); depth++)
        {
            if (callApps.Contains(row.Name))
            {
                root = row;
            }

            pid = row.ParentId;
        }

        return root;
    }

    /// <summary>True when <paramref name="processId"/> is <paramref name="rootId"/> or one of its descendants (six levels).</summary>
    public static bool IsInTree(uint processId, uint rootId, IReadOnlyDictionary<uint, ProcessRow> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var seen = new HashSet<uint>();
        for (var (pid, depth) = (processId, 0); depth < 7 && seen.Add(pid); depth++)
        {
            if (pid == rootId)
            {
                return true;
            }

            if (!table.TryGetValue(pid, out var row))
            {
                return false;
            }

            pid = row.ParentId;
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ProcessEntry32W
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32FirstW(nint snapshot, ProcessEntry32W* entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32NextW(nint snapshot, ProcessEntry32W* entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
