package com.pocketvr.stream;

import java.net.*;
import java.util.Locale;
import java.io.*;
import java.security.*;
import java.security.cert.*;
import javax.net.ssl.*;
import java.nio.charset.StandardCharsets;

final class Wire {
    interface Confirm { boolean confirm(String hash) throws InterruptedException; }
    interface Sink {
        boolean video(byte[] frame,int len) throws IOException;
        void audio(byte[] block,int len);
    }
    static class Rejected extends IOException { Rejected(String why){super(why);} }
    final Link link;
    private volatile Socket raw;
    private volatile boolean closed;
    Wire(Link link){this.link=link;}
    void close(){
        closed=true;
        Socket s=raw;
        if(s!=null)try{s.close();}catch(IOException ignored){}
    }
    private static String hash(X509Certificate cert) throws CertificateException{
        try{
            byte[] binary=MessageDigest.getInstance("SHA-256").digest(cert.getEncoded());
            StringBuilder sb=new StringBuilder();
            for(byte b:binary)sb.append(String.format(Locale.ROOT,"%02X",b&255));
            return sb.toString();
        }catch(NoSuchAlgorithmException e){throw new CertificateException(e);}
    }
    void receive(Confirm confirm,Sink sink) throws IOException,GeneralSecurityException,InterruptedException {
        final String[] peer=new String[1];
        X509TrustManager trust=new X509TrustManager(){
            @Override public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
            @Override public void checkClientTrusted(X509Certificate[] c,String a)throws CertificateException{throw new CertificateException();}
            @Override public void checkServerTrusted(X509Certificate[] c,String a)throws CertificateException{
                if(c==null||c.length==0) throw new CertificateException();
                String h=hash(c[0]);
                peer[0]=h;
                if(link.fingerprint!=null&&!h.equals(link.fingerprint))throw new CertificateException("Сменился ключ ПК");
                // Pairing by hand verifies the displayed fingerprint before sending the PIN.
            }
        };
        SSLContext ctx=SSLContext.getInstance("TLS");
        ctx.init(null,new TrustManager[]{trust},null);
        try(Socket tcp=new Socket()){
            raw=tcp;
            if(closed)return;
            tcp.setTcpNoDelay(true);
            tcp.connect(new InetSocketAddress(link.ip,8765),3200);
            tcp.setSoTimeout(6500);
            try(SSLSocket s=(SSLSocket)ctx.getSocketFactory().createSocket(tcp,"PocketVR",8765,true)){
                s.setEnabledProtocols(new String[]{"TLSv1.2"});
                try{s.startHandshake();}
                catch(SSLException e){
                    if(peer[0]!=null && link.fingerprint!=null && !link.fingerprint.equals(peer[0]))
                        throw new Rejected("Код изменился. Отсканируй новый QR на ПК.");
                    throw e;
                }
                if(peer[0]==null)throw new Rejected("Не удалось проверить ПК.");
                if(link.fingerprint==null) {
                    if(!confirm.confirm(peer[0].substring(0,8)))throw new Rejected("Проверка отменена. Сканируй QR на своём ПК.");
                    link.fingerprint=peer[0];
                }
                if(!peer[0].equals(link.fingerprint))throw new Rejected("Проверь код на ПК.");
                OutputStream out=s.getOutputStream();
                DataInputStream in=new DataInputStream(new BufferedInputStream(s.getInputStream(),65536));
                out.write(("PVR1 "+link.pin+"\n").getBytes(StandardCharsets.US_ASCII));out.flush();
                String answer=Link.response(in);
                if(answer.equals("PIN"))throw new Rejected("Неверный PIN. Введи 8 цифр с компьютера.");
                if(answer.equals("BUSY"))throw new IOException("ПК ещё завершает прошлое подключение.");
                if(!answer.equals("OK"))throw new Rejected("Нужна новая версия программы на ПК.");
                byte[] data=new byte[128*1024];
                while(!closed){
                    int kind=in.readUnsignedByte(), len=Link.length(kind,in.readInt());
                    if(data.length<len)data=new byte[Math.min(4194304,len+32768)];
                    in.readFully(data,0,len);
                    if(kind=='J'){
                        sink.video(data,len);
                        out.write(1);out.flush();
                    } else sink.audio(data,len);
                }
            }
        } finally {raw=null;}
    }
}
