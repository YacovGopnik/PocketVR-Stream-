using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Pocket {
internal enum StreamMode { Classic, Game, Lite }

// One request in flight in game modes. All timestamps are taken on the PC.
// A PVR1 acknowledgement comes after the phone handles the frame. It is not
// a measurement of panel scanout or of the latency of the game's own input.
internal sealed class FramePacer {
    readonly object gate=new object();
    readonly int limit;
    readonly Action<double,int> sample;
    readonly double[] started=new double[2], prepared=new double[2];
    int queued,head,confirmed;
    bool ended;
    double average,encode,previous;
    public FramePacer(bool game, Action<double,int> sample=null){
        limit=game?1:2;this.sample=sample;
    }
    public static double Now {get{return Stopwatch.GetTimestamp()*(1000.0/Stopwatch.Frequency);}}
    public void Register(double start,double ready){
        lock(gate){
            if(queued>=limit)throw new InvalidOperationException("Frame window exceeded");
            int slot=(head+queued)%2;
            started[slot]=start;prepared[slot]=ready-start;queued++;
        }
    }
    public bool Confirm(){
        double now=Now;
        lock(gate){
            if(queued==0 || ended)return false;
            previous=now-started[head];
            average=confirmed==0?previous:0.80*average+0.20*previous;
            encode=confirmed==0?prepared[head]:0.80*encode+0.20*prepared[head];
            sample?.Invoke(previous,queued);
            head=(head+1)%2;queued--;confirmed++;
            Monitor.Pulse(gate);
            return true;
        }
    }
    public void End(){lock(gate){ended=true;Monitor.PulseAll(gate);}}
    public void Stats(out int total,out double time,out double cpu,out double recent){
        lock(gate){total=confirmed;time=average;cpu=encode;recent=previous;}
    }
    // A timely ACK wakes the sender directly. No sleep/poll loop on the hot path.
    public bool Wait(double due, Func<bool> stopping){
        lock(gate){
            while(!ended && !stopping()){
                double now=Now;
                if(queued>0 && now-started[head]>8500)return false;
                if(queued<limit && now>=due)return true;
                int ms=queued>=limit?100:Math.Max(1,Math.Min(100,(int)Math.Ceiling(due-now)));
                Monitor.Wait(gate,ms);
            }
            return false;
        }
    }
}

// Downshift quickly, recover slowly. The first frame includes phone setup.
// Only feedback from newly confirmed frames may influence the scale.
internal sealed class AutoScale {
    static readonly int[] Heights={360,432,540,720};
    static readonly int[] Quality={40,45,51,56};
    int tier=2,slow,fast,seen;
    double nextUp;
    public int Height {get{return Heights[tier];}}
    public int JpegQuality {get{return Quality[tier];}}
    public bool Update(int confirmed,double ms,double now){
        if(confirmed==seen)return false;
        seen=confirmed;
        if(confirmed<=2)return false;
        slow=ms>36 ? slow+1 : Math.Max(0,slow-1);
        fast=ms<20 ? fast+1 : 0;
        if(tier>0 && (slow>=4 || ms>110)){
            tier--; nextUp=now+4000;
        }else if(tier<Heights.Length-1 && fast>=100 && now>=nextUp){
            tier++; nextUp=now+3000;
        }else return false;
        slow=fast=0;
        return true;
    }
}

internal sealed class TimerPeriod : IDisposable {
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    readonly bool active;
    public TimerPeriod(bool game){if(game)active=timeBeginPeriod(1)==0;}
    public void Dispose(){if(active)timeEndPeriod(1);}
}

// Capture directly into a small, top-down DIB so GDI+ need not rescale a
// full monitor-sized copy on each tick. The classic path stays available.
internal sealed class SmallDesktop : IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public uint Size;
        public int Width,Height;
        public ushort Planes,Bpp;
        public uint Compression,ImageSize;
        public int PpmX,PpmY;
        public uint Colors,Important;
    }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc,ref Header h,uint usage,out IntPtr raw,IntPtr file,uint offset);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc,int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dest,int x,int y,int width,int height,IntPtr src,int sx,int sy,int sw,int sh,int op);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc,int x,int y,IntPtr icon,int w,int h,uint step,IntPtr brush,uint flags);
    IntPtr dest,dib,old;
    readonly Rectangle region;
    readonly int width,height;
    public Bitmap Frame {get; private set;}
    public SmallDesktop(Rectangle area,int w,int h){
        region=area;width=w;height=h;
        IntPtr dc=GetDC(IntPtr.Zero);
        if(dc==IntPtr.Zero) throw new InvalidOperationException();
        try{
            dest=CreateCompatibleDC(dc);
            if(dest==IntPtr.Zero)throw new InvalidOperationException();
            var info=new Header{Size=40,Width=w,Height=-h,Planes=1,Bpp=32};
            IntPtr bits;
            dib=CreateDIBSection(dc,ref info,0,out bits,IntPtr.Zero,0);
            if(dib==IntPtr.Zero || bits==IntPtr.Zero)throw new InvalidOperationException();
            old=SelectObject(dest,dib);
            if(old==IntPtr.Zero || old==new IntPtr(-1))throw new InvalidOperationException();
            if(SetStretchBltMode(dest,3)==0)throw new InvalidOperationException();
            Frame=new Bitmap(w,h,w*4,PixelFormat.Format32bppRgb,bits);
        }catch{Dispose();throw;}
        finally{ReleaseDC(IntPtr.Zero,dc);}
    }
    public bool Read(){
        IntPtr dc=GetDC(IntPtr.Zero);
        if(dc==IntPtr.Zero)return false;
        try{
            if(!StretchBlt(dest,0,0,width,height,dc,region.X,region.Y,region.Width,region.Height,0x00CC0020))return false;
            Point pt=Cursor.Position;
            if(region.Contains(pt)){
                int size=Math.Max(14,32*width/region.Width);
                DrawIconEx(dest,(pt.X-region.Left)*width/region.Width,(pt.Y-region.Top)*height/region.Height,
                    Cursors.Default.Handle,size,size,0,IntPtr.Zero,3);
            }
            return GdiFlush();
        }finally{ ReleaseDC(IntPtr.Zero,dc); }
    }
    public void Dispose(){
        Frame?.Dispose();Frame=null;
        if(old!=IntPtr.Zero && old!=new IntPtr(-1))SelectObject(dest,old);
        if(dib!=IntPtr.Zero)DeleteObject(dib);
        if(dest!=IntPtr.Zero)DeleteDC(dest);
        old=dib=dest=IntPtr.Zero;
    }
}
}
