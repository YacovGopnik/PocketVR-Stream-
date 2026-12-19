using System;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Security.Authentication;
using System.Windows.Forms;
using System.IO;
using System.Threading;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;

namespace Pocket {
internal static class Program {
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread] static int Main(string[] args) {
        try{SetProcessDpiAwarenessContext(new IntPtr(-4));}catch{SetProcessDPIAware();}
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if(args.Contains("--selftest")){
            string log=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"selftest.txt");
            try{Test(log);if(Directory.Exists("test-classes"))TestJava(log);return 0;}catch(Exception e){File.AppendAllText(log,e.ToString());return 1;}
        }
        try{ Application.Run(new Desktop()); return 0; }
        catch(Exception e){MessageBox.Show(e.Message,"Pocket VR",MessageBoxButtons.OK,MessageBoxIcon.Error);return 1;}
    }
    static void TestJava(string log){
        foreach(var mode in new[]{StreamMode.Classic,StreamMode.Game,StreamMode.Lite})TestJava(log,mode);
    }
    static void TestJava(string log,StreamMode mode) {
        var address=Dns.GetHostAddresses(Dns.GetHostName()).First(ip=>ip.AddressFamily==AddressFamily.InterNetwork &&
            (ip.GetAddressBytes()[0]==10 || ip.GetAddressBytes()[0]==192 || ip.GetAddressBytes()[0]==172));
        using(var pair=new Pair())
        using(var host=new Host(pair,address,8765,new Rectangle(0,0,1280,720),mode==StreamMode.Lite?432:540,mode==StreamMode.Classic?30:60,55,true,(x,y)=>{},true,mode)){
            var start=new System.Diagnostics.ProcessStartInfo("java","-cp test-classes com.pocketvr.stream.PairTest "+pair.Link(address+":8765")){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            using(var j=System.Diagnostics.Process.Start(start)){
                if(!j.WaitForExit(30000)){j.Kill();throw new TimeoutException("Java integration");}
                File.AppendAllText(log,mode+" "+j.StandardOutput.ReadToEnd()+j.StandardError.ReadToEnd());
                Check(j.ExitCode==0,"Java integration");
            }
        }
    }
    static void Check(bool success,string error){if(!success)throw new Exception(error);}
    static void Test(string log){
        File.WriteAllText(log,"Pocket VR 1.1.0\r\n");
        using(var audio=new Sound(true)){
            for(int i=0;i<100;i++)audio.Submit(new byte[64],0,32,2,48000,true);
            audio.Submit(new byte[7],7,32,2,48000,true);
            audio.Submit(new byte[15],15,32,2,48000,true);
            Check(audio.Pop()==null,"Empty or partial audio must not reach the wire");
            audio.Submit(BitConverter.GetBytes(0.5f),4,32,1,48000,true);
            var pcm=audio.Pop();
            Check(pcm.Length==8 && pcm[4]==255 && pcm[5]==63 && pcm[6]==255 && pcm[7]==63,"PCM");
            var split=new byte[(2205+1)*4];
            split[2205*4]=23;
            audio.Submit(split,split.Length,16,2,44100,false);
            Check(audio.Pop().Length==8824 && audio.Pop()[4]==23 && audio.Pop()==null,"PCM split and offset");
            var large=new byte[1048576];
            audio.Submit(large,large.Length,32,2,192000,true);
            for(int i=0;i<4;i++)Check(audio.Pop().Length==38404,"Bounded PCM chunk");
            Check(audio.Pop()==null,"Bounded queue");
            File.AppendAllText(log,"Empty (x100), partial, mono float, stereo PCM, split, 1 MiB burst OK\r\n");
        }
        using(var form=new Desktop()){
            form.CreateControl();
            form.Show(); Application.DoEvents();
            using(var paint=new Bitmap(form.Width,form.Height)){
                form.DrawToBitmap(paint,new Rectangle(0,0,form.Width,form.Height));
                paint.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desktop.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            LatencyTests.CaptureTiming(log);
            using(var cap=new Capture(Screen.PrimaryScreen.Bounds,720,70,false)){
                cap.Grab(0);
                Check(cap.Jpeg.Length>100,"Screen JPEG");
                File.AppendAllText(log,"Desktop capture OK "+cap.Width+"x"+cap.Height+"\r\n");
            }
        }
        LatencyTests.Run(log);
        using(var pair=new Pair())
        using(var host=new Host(pair,IPAddress.Loopback,0,new Rectangle(0,0,1280,720),540,30,70,false,(x,y)=>{},true)){
            using(var bmp=pair.QR("127.0.0.1:"+host.Port))Check(bmp.Width>200,"QR");
            for(int i=0;i<3;i++) {
                using(var client=new TcpClient("127.0.0.1",host.Port)){
                    client.ReceiveTimeout=5000;
                    using(var s=new SslStream(client.GetStream(),false,(o,c,ch,e)=>Pair.Fingerprint(c)==pair.Hash)){
                        s.AuthenticateAsClient("PocketVR",null,SslProtocols.Tls12,false);
                        var b=Encoding.ASCII.GetBytes("PVR1 "+(i==0?"INVALID":pair.Code)+"\n");
                        s.Write(b,0,b.Length);
                        var result=Host.Line(s);
                        if(i==0){Check(result=="PIN","Wrong code");continue;}
                        Check(result=="OK","Handshake "+result);
                        for(int j=0;j<12;j++){
                            Check(s.ReadByte()=='J',"JPEG tag");
                            int size=0;
                            for(int k=0;k<4;k++)size=(size<<8)|s.ReadByte();
                            Check(size>0 && size<4194304,"size");
                            byte[] data=new BinaryReader(s).ReadBytes(size);
                            using(var ms=new MemoryStream(data))
                            using(var bmp=new Bitmap(ms)){
                                Check(bmp.Width==960&&bmp.Height==540&&bmp.GetPixel(300,200).R>210,"JPEG contents");
                            }
                            s.WriteByte(1);
                        }
                    }
                }
                Thread.Sleep(500);
            }
            File.AppendAllText(log,"PCM, QR, TLS, bad PIN, 24 frames, reconnect OK\r\n");
        }
    }
}

internal class Desktop : Form {
    static readonly Color Bg=Color.FromArgb(12,19,30),Card=Color.FromArgb(23,34,50),
        Accent=Color.FromArgb(102,238,199),White=Color.FromArgb(245,248,255),Muted=Color.FromArgb(178,194,214);
    ComboBox net,monitor,mode;
    CheckBox audio;
    Label address,code,status,tag,help,fp;
    PictureBox qr;
    Button toggle;
    Panel cover;
    Pair pair;
    Host host;
    Screen[] screens;
    List<IPAddress> ips;
    const int Port=8765;
    bool closed;
    static Font F(float size,bool bold=false){return new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);}
    Label TextAt(Control parent,string text,int x,int y,int w,int h,float size,Color color,bool bold=false){
        var l=new Label{Text=text,ForeColor=color,BackColor=Color.Transparent,Font=F(size,bold),Bounds=new Rectangle(x,y,w,h),TextAlign=ContentAlignment.MiddleLeft};
        parent.Controls.Add(l);return l;
    }
    ComboBox ListAt(Control parent,int y){
        var box=new ComboBox{Font=F(17),FlatStyle=FlatStyle.Flat,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=Bg,ForeColor=White,Bounds=new Rectangle(24,y,364,34)};
        parent.Controls.Add(box);return box;
    }
    Button ButtonAt(Control parent,string text,int x,int y,int w,int h,Color bg,Color fg){
        var b=new Button{Text=text,FlatStyle=FlatStyle.Flat,BackColor=bg,ForeColor=fg,Font=F(17,true),Bounds=new Rectangle(x,y,w,h),Cursor=Cursors.Hand};
        b.FlatAppearance.BorderSize=0;parent.Controls.Add(b);return b;
    }
    public Desktop(){
        SuspendLayout();
        Font=F(16);Text="Pocket VR Stream  •  1.1.0";
        StartPosition=FormStartPosition.CenterScreen;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(850,614);
        BackColor=Bg;MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedSingle;
        TextAt(this,"Pocket VR",26,13,170,54,30,White,true);
        TextAt(this,"STREAM   /   1.1.0",203,21,172,40,14,Accent,true);
        tag=TextAt(this,"",484,18,337,42,16,Accent,true);tag.TextAlign=ContentAlignment.MiddleRight;
        var left=new Panel{Bounds=new Rectangle(28,78,412,426),BackColor=Card};
        var right=new Panel{Bounds=new Rectangle(458,78,364,426),BackColor=Card};
        Controls.Add(left); Controls.Add(right);
        TextAt(left,"Сеть компьютера",24,14,240,26,15,Muted);
        var refresh=ButtonAt(left,"Обновить",271,10,117,32,Card,Accent);
        refresh.Click+=(o,e)=>{if(host==null)Reload();};
        net=ListAt(left,48);
        TextAt(left,"Что показать в шлеме",24,92,364,26,15,Muted);
        monitor=ListAt(left,126);
        TextAt(left,"Режим трансляции",24,171,364,26,15,Muted);
        mode=ListAt(left,205);
        mode.Items.AddRange(new object[]{
            "Игры  •  Авто 360–720p  /  до 60 FPS",
            "Игры  •  Лёгкий 432p  /  до 60 FPS",
            "540p   /   24 FPS    •    слабая сеть","720p   /   30 FPS    •    стандарт",
            "720p   /   60 FPS    •    движение","1080p   /   30 FPS    •    детали","1080p   /   60 FPS    •    быстрая сеть"});
        mode.SelectedIndex=0;
        audio=new CheckBox{Bounds=new Rectangle(24,260,364,32),ForeColor=White,Text="Передавать звук компьютера",Font=F(16),Checked=true};
        left.Controls.Add(audio);
        TextAt(left,"После старта виден весь выбранный монитор.",24,302,372,31,14,Muted);
        toggle=ButtonAt(left,"Начать трансляцию",24,346,364,56,Accent,Bg);
        toggle.Click+=(o,e)=>{ if(host==null) Start(); else Stop(); };
        TextAt(right,"Подключение телефона",24,14,330,32,21,White,true);
        qr=new PictureBox{Bounds=new Rectangle(65,57,234,234),BackColor=Color.White,SizeMode=PictureBoxSizeMode.Zoom};
        right.Controls.Add(qr);
        address=TextAt(right,"",16,300,332,31,18,White,true);
        code=TextAt(right,"",16,332,332,43,26,Accent,true);
        fp=TextAt(right,"",16,378,332,28,14,Muted);
        foreach(var l in new[]{address,code,fp}) l.TextAlign=ContentAlignment.MiddleCenter;
        cover=new Panel{Bounds=new Rectangle(0,0,364,426),BackColor=Card,Visible=false};
        right.Controls.Add(cover);cover.BringToFront();
        TextAt(cover,"●   В эфире",10,124,344,60,30,Accent,true).TextAlign=ContentAlignment.MiddleCenter;
        TextAt(cover,"Код скрыт на время показа.\nОстанови трансляцию, чтобы\nсоздать новое подключение.",15,188,334,105,17,White).TextAlign=ContentAlignment.MiddleCenter;
        status=TextAt(this,"",28,514,798,45,16,White,true);
        help=TextAt(this,"Оба устройства должны быть в одной локальной сети.",28,555,798,48,14,Muted);
        pair=new Pair();
        net.SelectedIndexChanged+=(o,e)=>ShowQR();
        Reload();
        ResumeLayout(true);
        Shown+=(o,e)=>{
            var wa=Screen.FromControl(this).WorkingArea;
            float k=Math.Min(1f,Math.Min((wa.Height-12f)/Height,(wa.Width-12f)/Width));
            if(k<1){
                Shrink(this,k);Scale(new SizeF(k,k));CenterToScreen();
            }
        };
        FormClosed+=(o,e)=>{closed=true;host?.Dispose();qr.Image?.Dispose();pair.Dispose();};
    }
    void Shrink(Control parent,float k){
        foreach(Control c in parent.Controls){c.Font=F(c.Font.Size*k,c.Font.Bold); Shrink(c,k);}
    }
    void Reload(){
        monitor.Items.Clear();screens=Screen.AllScreens.OrderByDescending(s=>s.Primary).ToArray();
        for(int i=0;i<screens.Length;i++){
            var s=screens[i];monitor.Items.Add(string.Format("Экран {0}    •    {1} × {2}{3}",i+1,s.Bounds.Width,s.Bounds.Height,s.Primary?"   (основной)":""));
        }
        if(screens.Length>0)monitor.SelectedIndex=0;
        net.Items.Clear();ips=new List<IPAddress>();
        foreach(var n in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
            .OrderByDescending(n=>n.GetIPProperties().GatewayAddresses.Count>0).ThenByDescending(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211)){
            foreach(var u in n.GetIPProperties().UnicastAddresses){
                var ip=u.Address; if(ip.AddressFamily!=AddressFamily.InterNetwork || ips.Contains(ip))continue;
                var b=ip.GetAddressBytes();
                if(!(b[0]==10 || b[0]==192&&b[1]==168 || b[0]==172&&b[1]>=16&&b[1]<=31 || b[0]==100&&b[1]>=64&&b[1]<=127))continue;
                ips.Add(ip);net.Items.Add(ip+"    •    "+n.Name);
            }
        }
        if(ips.Count>0)net.SelectedIndex=0;
        ShowQR();
    }
    void ShowQR(){
        qr.Image?.Dispose();qr.Image=null;code.Text=address.Text=fp.Text="";
        toggle.Enabled=net.SelectedIndex>=0 && monitor.SelectedIndex>=0;
        tag.Text="Показ выключен";
        if(!toggle.Enabled){
            qr.Visible=false;
            status.Text="Нет локального адреса. Подключи ПК к роутеру и нажми «Обновить».";
            return;
        }
        qr.Visible=true;
        var ep=ips[net.SelectedIndex]+":"+Port;
        address.Text=ep;
        code.Text="PIN   "+pair.Code.Substring(0,4)+" "+pair.Code.Substring(4);
        fp.Text="Проверка ПК    "+pair.Hash.Substring(0,8);
        try{ qr.Image=pair.QR(ep); }
        catch(Exception){qr.Visible=false;address.Text=ep+"  •  ввод вручную";}
        status.Text="Сначала запусти трансляцию. Затем отсканируй QR в приложении Pocket VR.";
        help.Text="Используй домашнюю сеть. При запросе Windows разреши доступ для частной сети.";
    }
    void Start(){
        try{
            int n=mode.SelectedIndex;
            var flow=n==0?StreamMode.Game:n==1?StreamMode.Lite:StreamMode.Classic;
            Host h=null;
            h=new Host(pair,ips[net.SelectedIndex],Port,screens[monitor.SelectedIndex].Bounds,
                new[]{540,432,540,720,720,1080,1080}[n],new[]{60,60,24,30,60,30,60}[n],new[]{51,43,55,68,60,74,65}[n],
                audio.Checked,(state,msg)=>{
                    if(closed)return;
                    try{ BeginInvoke(new Action(()=>{
                        if(host!=h)return;
                        if(state=="error"){ Stop();status.Text=msg;return; }
                        cover.Visible=state=="live";
                        status.Text=msg;
                        tag.Text=cover.Visible?"●   Трансляция идёт":"Жду телефон";
                        help.Text=cover.Visible?"«ПК» — обработка кадра. «Ответ» — от захвата до подтверждения телефоном, включая обработку ПК.":"Проверь, что выбран адрес домашней сети.";
                    })); }catch(InvalidOperationException){}
                },mode:flow);
            host=h;
            net.Enabled=monitor.Enabled=mode.Enabled=audio.Enabled=false;
            tag.Text="Жду телефон";
            status.Text="Открой Pocket VR на телефоне и отсканируй QR. Можно ввести адрес и PIN вручную.";
            toggle.Text="Остановить";toggle.BackColor=Color.LightSalmon;
        }catch(SocketException ex){ status.Text=ex.SocketErrorCode==SocketError.AddressAlreadyInUse?"Порт 8765 занят. Закрой старый сервер Pocket VR и попробуй снова.":"Проверь выбранную сеть. "+ex.Message; }
        catch(Exception e){status.Text=e.Message;}
    }
    void Stop(){
        var old=host;host=null;old?.Dispose();
        net.Enabled=monitor.Enabled=mode.Enabled=audio.Enabled=true;
        cover.Visible=false;toggle.Text="Начать трансляцию";toggle.BackColor=Accent;
        pair.Dispose();pair=new Pair();ShowQR();
    }
}
}
