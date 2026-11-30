using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;

internal sealed class LandingService : ServiceBase {
    const string Name = "ClaudeLandingA6000";
    readonly ManualResetEvent stopping = new ManualResetEvent(false);
    Thread worker;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Startup {
        public int size;
        public string reserved, desktop, title;
        public int x,y,width,height,charsX,charsY,fill,flags;
        public short show, reservedSize;
        public IntPtr reservedData,stdin,stdout,stderr;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr process,thread; public uint pid,tid; }
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateJobObject(IntPtr security,string name);
    [DllImport("kernel32",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job,int type,IntPtr value,uint size);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string exe,StringBuilder args,IntPtr sa,IntPtr ta,bool inherit,uint flags,IntPtr env,string dir,ref Startup startup,out ProcessInfo info);
    [DllImport("kernel32",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr handle,uint ms);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr process,uint code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    static void Require(bool ok){if(!ok)throw new Win32Exception();}
    void RunOnce(){
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),Name);
        string shell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        var args=new StringBuilder("\""+shell+"\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \""+Path.Combine(dir,"Run-Landing.ps1")+"\"");
        var job=CreateJobObject(IntPtr.Zero,null);Require(job!=IntPtr.Zero);
        var pi=new ProcessInfo();
        try {
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, compiled for x64.
            var bytes=new byte[144]; BitConverter.GetBytes(0x2000).CopyTo(bytes,16);
            var buf=Marshal.AllocHGlobal(bytes.Length);
            try {Marshal.Copy(bytes,0,buf,bytes.Length);Require(SetInformationJobObject(job,9,buf,(uint)bytes.Length));}
            finally {Marshal.FreeHGlobal(buf);}
            var startup=new Startup();startup.size=Marshal.SizeOf(startup);
            Require(CreateProcess(shell,args,IntPtr.Zero,IntPtr.Zero,false,0x08000004,IntPtr.Zero,dir,ref startup,out pi));
            if(!AssignProcessToJobObject(job,pi.process)){TerminateProcess(pi.process,1);throw new Win32Exception();}
            Require(ResumeThread(pi.thread)!=UInt32.MaxValue);
            while(!stopping.WaitOne(200) && WaitForSingleObject(pi.process,0)==258) {}
        } finally {
            CloseHandle(job);
            if(pi.process!=IntPtr.Zero){WaitForSingleObject(pi.process,5000);CloseHandle(pi.process);}
            if(pi.thread!=IntPtr.Zero)CloseHandle(pi.thread);
        }
    }
    protected override void OnStart(string[] args){
        stopping.Reset();
        worker=new Thread(delegate(){do {try{RunOnce();}catch(Win32Exception){} }while(!stopping.WaitOne(3000));});
        worker.IsBackground=true;worker.Start();
    }
    protected override void OnStop(){stopping.Set();worker.Join(10000);}
    static void Main(){ServiceBase.Run(new LandingService{ServiceName=Name});}
}
