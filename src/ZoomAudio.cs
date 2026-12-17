using System;
using System.Diagnostics;
using System.Threading;
using System.IO;
using System.Runtime.InteropServices;

// Only Windows process loopback (render audio of the selected application tree).
[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivation {
    [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
}
[Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), ComVisible(true)]
public interface ICallback {
    [PreserveSig] int ActivateCompleted(IActivation op);
}
[ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAgile {}
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public class Callback : ICallback, IAgile {
    public ManualResetEvent Ready = new ManualResetEvent(false);
    public int Status=-1;
    public object Activated;
    public int ActivateCompleted(IActivation op) {
        try { int hr=op.GetActivateResult(out Status,out Activated); if (hr<0) Status=hr; }
        catch(Exception e) { Status=e.HResult; }
        finally { Ready.Set(); }
        return 0;
    }
}
[StructLayout(LayoutKind.Sequential,Pack=2)]
public struct WaveFormat {
    public ushort format,channels;
    public int rate,bytes;
    public ushort align,bits,extra;
}
[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioClient {
    void Initialize(int mode,uint flags,long duration,long period,ref WaveFormat format,IntPtr session);
    void GetBufferSize(out uint frames);
    void GetStreamLatency(out long t);
    void GetCurrentPadding(out uint n);
    void IsFormatSupported();
    void GetMixFormat();
    void GetDevicePeriod();
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(IntPtr ev);
    void GetService(ref Guid id,[MarshalAs(UnmanagedType.IUnknown)] out object service);
}
[ComImport,Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICapture {
    void GetBuffer(out IntPtr p, out int frames,out int flags,IntPtr pos,IntPtr time);
    void ReleaseBuffer(int frames);
    void GetNextPacketSize(out int n);
}
class ZoomAudio {
    [StructLayout(LayoutKind.Explicit,Size=24)]
    struct BlobProp {
        [FieldOffset(0)] public ushort type;
        [FieldOffset(8)] public uint size;
        [FieldOffset(16)] public IntPtr data;
    }
    [DllImport("Mmdevapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, ref BlobProp prop, ICallback cb, out IActivation op);
    static IAudioClient Connect(int pid) {
        var cb = new Callback();
        var id = typeof(IAudioClient).GUID;
        var blob = new BlobProp { type=65, size=12, data=Marshal.AllocHGlobal(12) };
        try {
            Marshal.Copy(new int[]{1,pid,0},0,blob.data,3);
            IActivation op;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback",ref id,ref blob,cb,out op));
            if(!cb.Ready.WaitOne(5000)) throw new TimeoutException();
            GC.KeepAlive(op);
            Marshal.ThrowExceptionForHR(cb.Status);
            return (IAudioClient)cb.Activated;
        } finally {Marshal.FreeHGlobal(blob.data);}
    }
    static void Run(Process target, Process owner) {
        IAudioClient client=Connect(target.Id);
        var format=new WaveFormat {format=1,channels=2,rate=48000,bytes=192000,align=4,bits=16};
        using(var tick = new AutoResetEvent(false)) {
            client.Initialize(0,0x00060000,200000,0,ref format,IntPtr.Zero);
            client.SetEventHandle(tick.SafeWaitHandle.DangerousGetHandle());
            Guid guid=typeof(ICapture).GUID;
            object service;
            client.GetService(ref guid,out service);
            ICapture capture = (ICapture)service;
            byte[] raw = new byte[192000];
            using(Stream pipe = Console.OpenStandardOutput()){
                client.Start();
                try {
                    pipe.WriteByte(1);
                    pipe.Flush();
                    while(!owner.HasExited && !target.HasExited) {
                        if(!tick.WaitOne(180)) continue;
                        int n;
                        capture.GetNextPacketSize(out n);
                        while(n>0) {
                            IntPtr ptr;
                            int frames, flags;
                            capture.GetBuffer(out ptr,out frames,out flags,IntPtr.Zero,IntPtr.Zero);
                            int bytes=checked(frames*4);
                            try {
                                if(bytes>raw.Length) raw=new byte[bytes];
                                if((flags&2)!=0 || ptr==IntPtr.Zero) Array.Clear(raw,0,bytes);
                                else Marshal.Copy(ptr,raw,0,bytes);
                            } finally { capture.ReleaseBuffer(frames); }
                            pipe.Write(raw,0,bytes);
                            capture.GetNextPacketSize(out n);
                        }
                    }
                } finally { client.Stop(); }
            }
        }
    }
    [MTAThread]
    static int Main(string[] args) {
        try {
            if(args.Length!=2) return 2;
            using(Process target=Process.GetProcessById(int.Parse(args[0])))
            using(Process owner=Process.GetProcessById(int.Parse(args[1]))) {
                string selected=Environment.GetEnvironmentVariable("ZC_TARGET_PROCESS") ?? "Zoom.exe";
                if(!String.Equals(target.ProcessName+".exe",selected,StringComparison.OrdinalIgnoreCase))return 3;
                Run(target,owner);
            }
            return 0;
        } catch(IOException) { return 0; }
          catch(Exception e) { Console.Error.WriteLine(e.ToString()); return 1; }
    }
}
