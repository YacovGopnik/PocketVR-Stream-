package com.pocketvr.stream;

import android.media.*;
import android.os.SystemClock;
import java.io.*;
import java.util.concurrent.*;
import java.net.*;
import javax.net.ssl.SSLException;

final class Playback extends Thread implements Wire.Sink {
    interface Listener {
        void state(Playback src,boolean live,String message);
        void verify(Playback src,String shortCode,ArrayBlockingQueue<Boolean> reply);
        void exit(Playback src,String reason);
    }
    private final Wire wire;
    private final Screen screen;
    private final Listener listener;
    private volatile boolean ended;
    volatile boolean sound;
    private boolean got,hasAudio,badAudio;
    private AudioTrack track;
    private int rate,frameCount,attempts;
    private long since,lastVideo;
    Playback(Link link,Screen view,Listener listener,boolean sound){
        super("PocketVR-receiver");this.screen=view;this.listener=listener;wire=new Wire(link);this.sound=sound;
    }
    void end(){
        ended=true;
        interrupt();
        new Thread(wire::close,"PocketVR-close").start();
    }
    @Override public void run(){
        while(!ended){
            String issue="ПК закрыл соединение.";
            got=hasAudio=badAudio=false;
            frameCount=0;
            lastVideo=0;
            try {
                wire.receive(hash->{
                    ArrayBlockingQueue<Boolean> q=new ArrayBlockingQueue<>(1);
                    listener.verify(this,hash,q);
                    return Boolean.TRUE.equals(q.poll(28,TimeUnit.SECONDS));
                },this);
            } catch(Wire.Rejected e){
                if(!ended)listener.exit(this,e.getMessage());return;
            } catch(InterruptedException e){return;}
            catch(SocketTimeoutException e){issue="ПК не отвечает. Проверь Wi-Fi и разрешение в брандмауэре.";}
            catch(SSLException e){issue="Сбой TLS. Закрой старый сервер и запусти Pocket VR 1.0.";}
            catch(ConnectException | NoRouteToHostException e){issue="Нет связи. Проверь сеть и нажми «Начать трансляцию» на ПК.";}
            catch(EOFException e){issue="Поток остановлен на ПК.";}
            catch(Exception e){issue="Связь прервалась. "+(e.getMessage()==null?"":e.getMessage());}
            finally{freeAudio();}
            if(ended)return;
            if(++attempts>5){listener.exit(this,issue+" Проверь адрес и отсканируй QR заново.");return;}
            listener.state(this,false,issue+"\nПовтор "+attempts+" из 5");
            try{sleep(Math.min(3200,attempts*850));}catch(InterruptedException e){return;}
        }
    }
    @Override public boolean video(byte[] frame,int n) throws IOException {
        if(ended)return false;
        long now=SystemClock.elapsedRealtime();
        if(!screen.drawFrame(frame,n)){
            if(lastVideo==0)lastVideo=now;
            if(now-lastVideo>4000)throw new IOException("Поверхность экрана недоступна.");
            return false;
        }
        lastVideo=now;
        if(!got){
            got=true;since=now;
            listener.state(this,true,"Идёт показ");
        }
        frameCount++;
        if(now-since>=1200){
            int fps=Math.round(frameCount*1000f/(now-since));
            String info=badAudio?"звук недоступен":!sound?"без звука":hasAudio?"звук включён":"нет аудиоданных";
            listener.state(this,true,fps+" FPS   ·   "+info);
            since=now;frameCount=0;attempts=0;
        }
        return true;
    }
    @Override public void audio(byte[] block,int len){
        if(!sound||ended){freeAudio();return;}
        if(badAudio)return;
        int hz=((block[0]&255)<<24)|((block[1]&255)<<16)|((block[2]&255)<<8)|(block[3]&255);
        if(hz<8000||hz>192000)return;
        try{
            if(track==null || hz!=rate){
                freeAudio();
                rate=hz;
                int mask=AudioFormat.CHANNEL_OUT_STEREO, enc=AudioFormat.ENCODING_PCM_16BIT;
                int min=AudioTrack.getMinBufferSize(hz,mask,enc);
                if(min<=0)throw new IllegalArgumentException();
                track=new AudioTrack(AudioManager.STREAM_MUSIC,hz,mask,enc,Math.max(min,(hz/8)*4),AudioTrack.MODE_STREAM);
                track.play();
            }
            int wrote=track.write(block,4,len-4,AudioTrack.WRITE_NON_BLOCKING);
            if(wrote<0)throw new IllegalStateException();
            hasAudio=true;
        }catch(RuntimeException e){freeAudio();badAudio=true;}
    }
    private void freeAudio(){
        if(track!=null){try{track.release();}catch(RuntimeException ignored){}track=null;}
    }
}
