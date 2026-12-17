using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SkinPlayer.Visuals;

/// <summary>
/// Starts a program that may do almost nothing: an AppContainer without capabilities (no network, none of the user's files),
/// in a job that ends with the app, can't start other programs and has limited memory. It talks through two pipes.
/// </summary>
sealed unsafe class Sandbox : IDisposable
{
    readonly nint _job, _process; readonly AnonymousPipeServerStream _in, _out;
    public Stream ToIt => _in; public Stream FromIt => _out; public int Id { get; }
    public bool Running => WaitForSingleObject(_process, 0) != 0;

    static nint _sid;
    const string Name = "SkinPlayer.Visualisers";
    /// <summary>Windows wants the sandbox registered for this user before something can start in it. <see cref="Unregister"/> takes that back.</summary>
    static nint Sid
    {
        get
        {
            if (_sid != 0) return _sid; int hr = CreateAppContainerProfile(Name, "SMP visualisers", "Runs original visualisers apart from everything else", 0, 0, out _sid);
            if (hr == unchecked((int)0x800700B7)) hr = DeriveAppContainerSidFromAppContainerName(Name, out _sid); // there already
            Marshal.ThrowExceptionForHR(hr); return _sid;
        }
    }
    public static void Unregister() { if (_sid != 0) { DeleteAppContainerProfile(Name); _sid = 0; } }

    /// <summary>Lets the sandbox read a folder of the app's own.</summary>
    public static void LetRead(string folder)
    {
        var d = new DirectoryInfo(folder); var s = d.GetAccessControl();
        s.AddAccessRule(new(new SecurityIdentifier(Sid), FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow)); d.SetAccessControl(s);
    }

    public Sandbox(string exe, string arguments)
    {
        _in = new(PipeDirection.Out, HandleInheritability.Inheritable, 1 << 14); _out = new(PipeDirection.In, HandleInheritability.Inheritable, 1 << 20);
        _job = CreateJobObject(0, null);
        var limits = new JobLimits { Flags = 0x2000 | 0x8 | 0x100, ActiveProcesses = 1, ProcessMemory = 512 << 20 }; // ends with the app, one process, 512 MB
        if (_job == 0 || !SetInformationJobObject(_job, 9, &limits, sizeof(JobLimits))) throw new Win32Exception();
        int ui = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x40 | 0x80; SetInformationJobObject(_job, 4, &ui, 4); // no clipboard, other programs' windows, screen settings or shutting down
        nint size = 0; InitializeProcThreadAttributeList(0, 2, 0, ref size); var list = Marshal.AllocHGlobal(size);
        try
        {
            if (!InitializeProcThreadAttributeList(list, 2, 0, ref size)) throw new Win32Exception();
            var caps = new Capabilities { Container = Sid }; nint i = _in.ClientSafePipeHandle.DangerousGetHandle(), o = _out.ClientSafePipeHandle.DangerousGetHandle(); var handles = stackalloc nint[2] { i, o };
            if (!UpdateProcThreadAttribute(list, 0, 0x20009, &caps, sizeof(Capabilities), 0, 0) || !UpdateProcThreadAttribute(list, 0, 0x20002, handles, 2 * sizeof(nint), 0, 0)) throw new Win32Exception();
            var start = new StartupEx { Size = sizeof(StartupEx), Flags = 0x100, In = i, Out = o, Attributes = list }; ProcessInfo p;
            fixed (char* line = $"\"{exe}\" {arguments}\0".ToCharArray())
                if (!CreateProcess(exe, line, 0, 0, true, 0x80000 | 0x4 | 0x08000000, 0, Path.GetDirectoryName(exe), &start, &p)) throw new Win32Exception();
            _process = p.Process; Id = p.Id;
            if (!AssignProcessToJobObject(_job, p.Process)) { var e = new Win32Exception(); TerminateProcess(p.Process, 1); throw e; }
            ResumeThread(p.Thread); CloseHandle(p.Thread);
        }
        finally { Marshal.FreeHGlobal(list); _in.DisposeLocalCopyOfClientHandle(); _out.DisposeLocalCopyOfClientHandle(); }
    }

    int _gone;
    /// <summary>Ends the program at once, which also ends any reading or writing that waits for it.</summary>
    public void Dispose() { if (Interlocked.Exchange(ref _gone, 1) != 0) return; TerminateProcess(_process, 1); CloseHandle(_job); CloseHandle(_process); try { _in.Dispose(); } catch { } try { _out.Dispose(); } catch { } }

    [StructLayout(LayoutKind.Sequential)] struct Capabilities { public nint Container, List; public int Count, Spare; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public nint Process, Thread; public int Id, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] struct StartupEx { public long Size; public nint R, Desktop, Title; public int X, Y, W, H, CX, CY, Fill, Flags; public short Show, R2; public nint R3, In, Out, Err, Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct JobLimits { public long PerProcessTime, PerJobTime; public int Flags; public nint Min, Max; public int ActiveProcesses; public nint Affinity; public int Priority, Scheduling; public ulong a, b, c, d, e, f; public nint ProcessMemory, JobMemory, PeakProcess, PeakJob; }
    [DllImport("userenv.dll", CharSet = CharSet.Unicode)] static extern int CreateAppContainerProfile(string name, string title, string about, nint caps, int n, out nint sid);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode)] static extern int DeleteAppContainerProfile(string name);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode)] static extern int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateJobObject(nint a, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(nint job, int what, void* p, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(nint list, int n, int flags, ref nint size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(nint list, int flags, nint what, void* value, nint size, nint a, nint b);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string exe, char* line, nint a, nint b, bool inherit, uint flags, nint env, string? dir, StartupEx* start, ProcessInfo* info);
    [DllImport("kernel32.dll")] static extern int ResumeThread(nint t);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(nint p, int code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll")] static extern int WaitForSingleObject(nint h, int ms);
}
