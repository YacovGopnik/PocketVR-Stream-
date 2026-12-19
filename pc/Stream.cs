using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Diagnostics;
using QRCoder;
using NAudio.Wave;

namespace Pocket {
internal sealed class Pair : IDisposable {
    public readonly X509Certificate2 Cert;
    public readonly string Hash, Code;
    public Pair() {
        using (var rsa = RSA.Create()) {
            rsa.KeySize = 2048;
            var req = new CertificateRequest("CN=PocketVR",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,true));
            using (var c=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(7))) {
                var pass=Guid.NewGuid().ToString("N");
                Cert=new X509Certificate2(c.Export(X509ContentType.Pfx,pass),pass,X509KeyStorageFlags.UserKeySet);
            }
        }
        Hash=Fingerprint(Cert);
        var b=new byte[4];
        using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(b);
        Code=(BitConverter.ToUInt32(b,0)%100000000).ToString("D8");
    }
    public static string Fingerprint(X509Certificate c) {
        using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(c.GetRawCertData())).Replace("-","");
    }
    public string Link(string address) { return "pvr://"+address+"/"+Code+"/"+Hash; }
    public Bitmap QR(string address) {
        using (var gen=new QRCodeGenerator())
        using (var data=gen.CreateQrCode(Link(address),QRCodeGenerator.ECCLevel.M))
        using (var qr=new QRCode(data)) return qr.GetGraphic(7);
    }
    public void Dispose(){ Cert.Dispose(); }
}

internal sealed class Capture : IDisposable {
    readonly Rectangle source;
    Bitmap screen,scaled;
    SmallDesktop small;
    public bool Direct {get{return small!=null;}}
    Graphics target,resize;
    readonly ImageCodecInfo encoder=ImageCodecInfo.GetImageEncoders().First(e=>e.FormatID==ImageFormat.Jpeg.Guid);
    readonly EncoderParameters config=new EncoderParameters(1);
    public readonly MemoryStream Jpeg=new MemoryStream(384*1024);
    public readonly int Width,Height;
    readonly bool test;
    public Capture(Rectangle area, int height, int quality, bool pattern, bool direct=false) {
        test=pattern;
        source=area;
        double scale=Math.Min(1,Math.Min((double)height/area.Height, (height*16.0/9)/area.Width));
        Width=Math.Max(2,(int)(area.Width*scale)&~1);
        Height=Math.Max(2,(int)(area.Height*scale)&~1);
        config.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)quality);
        if(direct && !pattern) {
            try { small=new SmallDesktop(area,Width,Height); }
            catch { small=null; }
        }
        if(small==null)InitClassic();
    }
    void InitClassic(){
        var area=source;
        screen=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
        target=Graphics.FromImage(screen);
        if(Width!=area.Width || Height!=area.Height) {
            scaled=new Bitmap(Width,Height,PixelFormat.Format24bppRgb);
            resize=Graphics.FromImage(scaled);
            resize.CompositingMode=CompositingMode.SourceCopy;
            resize.InterpolationMode=InterpolationMode.Bilinear;
            resize.PixelOffsetMode=PixelOffsetMode.Half;
        }
    }
    public void Grab(int num) {
        Jpeg.Position=0; Jpeg.SetLength(0);
        if(small!=null) {
            if(small.Read()){
                small.Frame.Save(Jpeg,encoder,config);
                return;
            }
            small.Dispose();small=null;
            InitClassic();
        }
        if (test) {
            target.Clear(Color.FromArgb(13,25,42));
            target.FillRectangle(Brushes.MediumTurquoise, (num*9)%screen.Width,0,20,screen.Height);
            target.FillRectangle(Brushes.Coral, screen.Width/5,screen.Height/4,screen.Width/3,screen.Height/3);
        } else {
            target.CopyFromScreen(source.Location,Point.Empty,source.Size,CopyPixelOperation.SourceCopy);
            var p=System.Windows.Forms.Cursor.Position;
            if(source.Contains(p)) {
                p.Offset(-source.X,-source.Y);
                var ptr=System.Windows.Forms.Cursors.Default;
                ptr.Draw(target,new Rectangle(p,ptr.Size));
            }
        }
        if(resize!=null) resize.DrawImage(screen,new Rectangle(0,0,Width,Height),0,0,screen.Width,screen.Height,GraphicsUnit.Pixel);
        (scaled??screen).Save(Jpeg,encoder,config);
    }
    public void Dispose() {
        config.Dispose(); small?.Dispose(); target?.Dispose(); resize?.Dispose(); scaled?.Dispose(); screen?.Dispose(); Jpeg.Dispose();
    }
}

internal sealed class Sound : IDisposable {
    WasapiLoopbackCapture source;
    readonly Queue<byte[]> queue=new Queue<byte[]>();
    public volatile bool Fault;
    const int QueueLimit=4;
    public Sound(bool simulated=false){
        if(simulated)return;
        try {
            source=new WasapiLoopbackCapture();
            var format=source.WaveFormat;
            int bits=format.BitsPerSample, channels=format.Channels, rate=format.SampleRate;
            if((bits!=32 && bits!=16) || rate<8000 || rate>192000 || channels<1) throw new NotSupportedException();
            bool fp=format.Encoding==WaveFormatEncoding.IeeeFloat ||
                (format is WaveFormatExtensible ext && ext.SubFormat==new Guid("00000003-0000-0010-8000-00aa00389b71"));
            source.DataAvailable+=(s,e)=>Submit(e.Buffer,e.BytesRecorded,bits,channels,rate,fp);
            source.RecordingStopped+=(s,e)=>{ if(e.Exception!=null) Fault=true; };
            source.StartRecording();
        } catch { Fault=true; }
    }
    // WASAPI can signal DataAvailable with no complete sample. The four-byte
    // sample rate alone is not an audio packet in the original PVR1 receiver.
    internal void Submit(byte[] src,int len,int bits,int channels,int rate,bool fp) {
        if(src==null || len<=0 || len>src.Length || (bits!=16 && bits!=32) ||
           channels<1 || channels>256 || rate<8000 || rate>192000)return;
        int stride=channels*(bits/8);
        if(len%stride!=0)return;
        int total=len/stride, chunk=rate/20; // at most 50 ms, even after a stalled capture
        int first=Math.Max(0,total-QueueLimit*chunk);
        for(int i=first;i<total;i+=chunk){
            int count=Math.Min(chunk,total-i);
            var data=ConvertAudio(src,i*stride,count,bits,channels,rate,fp);
            lock(queue){
                if(queue.Count>=QueueLimit)queue.Dequeue();
                queue.Enqueue(data);
            }
        }
    }
    static byte[] ConvertAudio(byte[] src,int offset,int n,int bits,int channels,int rate,bool fp) {
        int step=bits/8;
        var data=new byte[4+n*4];
        Host.Int32(data,0,rate);
        for(int i=0;i<n;i++) for(int c=0;c<2;c++) {
            int k=offset+(i*channels+Math.Min(channels-1,c))*step;
            int value=bits==16 ? BitConverter.ToInt16(src,k) : fp ? (int)(Math.Max(-1f,Math.Min(1f,BitConverter.ToSingle(src,k)))*32767f) : BitConverter.ToInt32(src,k)>>16;
            data[4+4*i+c*2]=(byte)value; data[5+4*i+c*2]=(byte)(value>>8);
        }
        return data;
    }
    public byte[] Pop(bool fresh=false){
        lock(queue){
            if(fresh)while(queue.Count>2)queue.Dequeue();
            return queue.Count==0 ? null : queue.Dequeue();
        }
    }
    public void Dispose(){ try{source?.StopRecording();}catch{} try{source?.Dispose();}catch{} }
}

internal sealed class Host : IDisposable {
    readonly Pair pair;
    readonly Rectangle bounds;
    readonly int fps,height,quality;
    readonly bool audio,pattern;
    readonly StreamMode mode;
    readonly Action<double,int> observed;
    readonly Action<string,string> report;
    readonly TcpListener listener;
    readonly object gate=new object();
    readonly HashSet<TcpClient> sockets=new HashSet<TcpClient>();
    volatile bool closed;
    TcpClient current;
    int bad;
    DateTime limit;
    public int Port {get{return ((IPEndPoint)listener.LocalEndpoint).Port;}}
    public Host(Pair pair,IPAddress ip,int port,Rectangle area,int height,int fps,int quality,
            bool audio,Action<string,string> report,bool pattern=false,StreamMode mode=StreamMode.Classic,Action<double,int> observed=null){
        this.mode=mode; this.observed=observed;
        this.pair=pair; bounds=area; this.fps=fps; this.height=height;this.quality=quality;
        this.audio=audio; this.report=report; this.pattern=pattern;
        listener=new TcpListener(ip,port);
        listener.ExclusiveAddressUse=true;
        listener.Start(6);
        Run(Accept);
    }
    static void Run(ThreadStart act){ new Thread(act){IsBackground=true}.Start(); }
    void Accept(){
        while(!closed){
            try {
                var c=listener.AcceptTcpClient();
                lock(gate){
                    if(closed || sockets.Count>=5 || DateTime.UtcNow<limit){c.Close();continue;}
                    sockets.Add(c);
                }
                Run(()=>Service(c));
            } catch(Exception e) {
                if(!closed) report("error","Сеть недоступна. "+e.Message);
                break;
            }
        }
    }
    static void Reply(Stream s,string str){
        byte[] b=Encoding.ASCII.GetBytes(str+"\n"); s.Write(b,0,b.Length);
    }
    public static string Line(Stream s){
        var b=new StringBuilder();
        while(b.Length<64){
            int c=s.ReadByte();
            if(c==-1)throw new EndOfStreamException();
            if(c==10)return b.ToString();
            if(c<32 || c>126)break;
            b.Append((char)c);
        }
        throw new InvalidDataException();
    }
    internal static void Int32(byte[] dest,int i,int value){
        dest[i]=(byte)(value>>24); dest[i+1]=(byte)(value>>16); dest[i+2]=(byte)(value>>8);dest[i+3]=(byte)value;
    }
    static void Packet(Stream s,char type,byte[] buf,int count,ref byte[] pack){
        if(type=='A' && (count<8 || count>524288 || count%4!=0 || count>buf.Length))return;
        if(type=='J' && (count<4 || count>4194304 || count>buf.Length))throw new InvalidDataException("Некорректный кадр");
        if(pack.Length<count+5)pack=new byte[count+5+16384];
        pack[0]=(byte)type;Int32(pack,1,count);
        Buffer.BlockCopy(buf,0,pack,5,count);
        s.Write(pack,0,count+5);
    }
    void Service(TcpClient c){
        bool active=false;
        string why="Телефон отключился. Жду повторного подключения.";
        try{
            c.NoDelay=true;c.SendBufferSize=131072;c.ReceiveTimeout=35000;c.SendTimeout=3500;
            using(var tls=new SslStream(c.GetStream(),false)){
                tls.AuthenticateAsServer(pair.Cert,false,SslProtocols.Tls12,false);
                if(Line(tls)!="PVR1 "+pair.Code) {
                    lock(gate) if(++bad>=5){limit=DateTime.UtcNow.AddSeconds(15);bad=0;}
                    Reply(tls,"PIN"); return;
                }
                lock(gate) {
                    if(closed)return;
                    if(current!=null){ Reply(tls,"BUSY"); return; }
                    current=c;active=true;bad=0;
                }
                Reply(tls,"OK");
                report("live","Телефон подключён. Отправляю экран…");
                bool game=mode!=StreamMode.Classic;
                var pacer=new FramePacer(game,observed);
                c.ReceiveTimeout=8500;
                Run(()=>{
                    try{while(!closed && tls.ReadByte()==1 && pacer.Confirm()){}}
                    catch(Exception ex){Debug.WriteLine(ex.Message);}
                    finally{pacer.End();}
                });
                using(var timing=new TimerPeriod(game))
                using(var sound=audio ? new Sound(pattern) : null) {
                    StreamFrames(tls,pacer,sound,game);
                }
            }
        } catch(IOException){} catch(SocketException){} catch(ObjectDisposedException){} catch(AuthenticationException){}
        catch(Exception ex){if(active)why="Сбой захвата. "+ex.Message;}
        finally{
            try{c.Close();}catch{}
            lock(gate) {
                sockets.Remove(c);
                if(current==c){current=null;if(!closed)report("wait",why);}
            }
        }
    }
    void StreamFrames(SslStream tls,FramePacer pacer,Sound sound,bool game){
        int sent=0,last=0;
        var auto=mode==StreamMode.Game?new AutoScale():null;
        double since=FramePacer.Now,next=since,lastSound=since-3000,interval=1000.0/fps;
        long bytes=0;
        byte[] pack=new byte[192*1024];
        Capture cap=null;
        Func<bool> stopping=()=>closed;
        try{
            while(pacer.Wait(next,stopping)){
                pacer.Stats(out int count,out double response,out double cpu,out double recent);
                if(auto!=null && auto.Update(count,recent,FramePacer.Now)){
                    cap?.Dispose();cap=null;
                }
                if(cap==null) cap=new Capture(bounds,auto?.Height??height,auto?.JpegQuality??quality,pattern,game);
                double start=FramePacer.Now;
                // Draw a fresh sample only once the old frame has been handled.
                // Keep sub-millisecond cadence error but never catch up a backlog.
                next=Math.Max(start-1,next)+interval;
                cap.Grab(sent);
                if(closed)return;
                int len=(int)cap.Jpeg.Length;
                pacer.Register(start,FramePacer.Now);
                Packet(tls,'J',cap.Jpeg.GetBuffer(),len,ref pack);
                sent++;bytes+=len;
                if(pattern && sound!=null){
                    int size=new[]{2880*8,0,960*8,7}[sent%4];
                    sound.Submit(new byte[size],size,32,2,48000,true);
                }
                // Place fresh sound immediately behind each video frame. If a
                // link stalls, no more bytes are queued until it recovers.
                if(sound!=null){
                    for(int i=0;i<(game?2:4);i++){
                        var a=sound.Pop(game);if(a==null)break;
                        Packet(tls,'A',a,a.Length,ref pack);
                        bytes+=a.Length;lastSound=FramePacer.Now;
                    }
                }
                double elapsed=FramePacer.Now-since;
                if(elapsed>=1000 && count>last){
                    string soundInfo=sound==null?"без звука":sound.Fault?"сбой звука":
                        FramePacer.Now-lastSound>2000?"нет аудиоданных":"со звуком";
                    report("live",string.Format("{0}×{1}   •   {2:0} FPS   •   {3:0.0} Мбит/с   •   ПК {4:0} мс   •   Ответ {5:0} мс   •   {6}",
                        cap.Width,cap.Height,(count-last)*1000.0/elapsed,bytes*0.008/elapsed,cpu,response,soundInfo));
                    last=count;bytes=0;since=FramePacer.Now;
                }
            }
        }finally{cap?.Dispose();}
    }
    public void Dispose(){
        closed=true;listener.Stop();
        lock(gate)foreach(var c in sockets)try{c.Close();}catch{}
    }
}
}
