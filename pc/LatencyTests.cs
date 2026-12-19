using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Pocket {
internal static class LatencyTests {
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static double Percentile(List<double> values,double p) {
        double[] a=values.OrderBy(x=>x).ToArray();
        return a[(int)Math.Floor((a.Length-1)*p)];
    }
    public static void CaptureTiming(string log){
        foreach(bool quick in new[]{false,true}){
            using(var cap=new Capture(Screen.PrimaryScreen.Bounds,540,51,false,quick)){
                var samples=new List<double>();
                for(int i=0;i<27;i++){
                    double start=FramePacer.Now;
                    cap.Grab(i);
                    if(i>=3)samples.Add(FramePacer.Now-start);
                }
                Check(cap.Direct==quick,"Direct capture failed on test desktop");
                cap.Jpeg.Position=0;
                using(var b=new Bitmap(cap.Jpeg)){
                    Check(b.Width==cap.Width&&b.Height==cap.Height,"Invalid desktop dimensions");
                    int min=255,max=0;
                    for(int y=1;y<b.Height;y+=12)for(int x=1;x<b.Width;x+=12){
                        var c=b.GetPixel(x,y);
                        min=Math.Min(min,(int)c.G);max=Math.Max(max,(int)c.G);
                    }
                    Check(max-min>50,"Empty desktop capture");
                }
                File.AppendAllText(log,string.Format("Capture {0} {1}x{2} median={3:F2}ms p95={4:F2}ms (24 samples)\r\n",quick?"scaled":"classic",cap.Width,cap.Height,Percentile(samples,.5),Percentile(samples,.95)));
            }
        }
    }
    public static void Run(string log){
        var a=new AutoScale();
        Check(a.Height==540,"Unexpected default scale");
        for(int i=1;i<=12;i++)a.Update(i,60,60*i);
        Check(a.Height==360,"Backoff did not reach minimum");
        for(int i=13;i<=120;i++)a.Update(i,10,i*20);
        Check(a.Height==360,"Recovery too early");
        for(int i=121;i<=900;i++)a.Update(i,12,i*20);
        Check(a.Height==720,"Good link did not recover");
        using(var audio=new Sound(true)){
            for(int i=1;i<=4;i++)audio.Submit(BitConverter.GetBytes(i),4,16,2,48000,false);
            Check(audio.Pop(true)[4]==3 && audio.Pop(true)[4]==4 && audio.Pop(true)==null,"Stale PCM");
        }
        File.AppendAllText(log,"Scale 540 to 360 to 720, hysteresis, stale PCM OK\r\n");
        // Run both sender schedules against an identical slow serial receiver.
        // Freeze quality at 540p for this comparison so it isolates queue depth.
        Delay(log,StreamMode.Classic);
        Delay(log,StreamMode.Lite);
        Delay(log,StreamMode.Game);
    }
    static void Delay(string log,StreamMode mode){
        const int frames=32;
        var samples=new List<double>();
        int max=0;
        var heights=new HashSet<int>();
        using(var done=new ManualResetEventSlim())
        using(var pair=new Pair())
        using(var host=new Host(pair,IPAddress.Loopback,0,new Rectangle(0,0,1280,720),540,60,51,false,
            (x,y)=>{},true,mode,(ms,n)=>{
                max=Math.Max(max,n);
                samples.Add(ms);
                if(samples.Count==frames)done.Set();
            }))
        using(var c=new TcpClient("127.0.0.1",host.Port)){
            c.ReceiveTimeout=6000; c.NoDelay=true;
            using(var s=new SslStream(c.GetStream(),false,(o,cert,chain,err)=>Pair.Fingerprint(cert)==pair.Hash)){
                s.AuthenticateAsClient("PocketVR",null,SslProtocols.Tls12,false);
                var b=Encoding.ASCII.GetBytes("PVR1 "+pair.Code+"\n");
                s.Write(b,0,b.Length);
                Check(Host.Line(s)=="OK","Slow peer handshake");
                var reader=new BinaryReader(s);
                for(int j=0;j<frames;j++){
                    Check(s.ReadByte()=='J',"Expected video");
                    int size=0;
                    for(int k=0;k<4;k++)size=(size<<8)|s.ReadByte();
                    Check(size>0&&size<4194304,"Invalid length");
                    var data=reader.ReadBytes(size);
                    using(var ms=new MemoryStream(data))
                    using(var pic=new Bitmap(ms)){
                        Check(pic.Width*9==pic.Height*16,"Image distorted");
                        heights.Add(pic.Height);
                    }
                    Thread.Sleep(45);
                    s.WriteByte(1);
                }
                Check(done.Wait(3000),"Last ACK lost");
                Check(max==(mode==StreamMode.Classic?2:1),"Incorrect outstanding frame count");
                if(mode==StreamMode.Game)Check(heights.Contains(360)&&heights.Contains(540),"Adaptive wire resolution");
                var warm=samples.Skip(4).ToList();
                File.AppendAllText(log,string.Format("Simulated 45ms receiver / {0} / max outstanding={1} / capture to ACK median={2:F2} ms p95={3:F2} ms / heights={4}\r\n",
                    mode,max,Percentile(warm,.5),Percentile(warm,.95),string.Join(",",heights)));
            }
        }
    }
}
}
