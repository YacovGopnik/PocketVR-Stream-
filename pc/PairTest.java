package com.pocketvr.stream;

import java.io.ByteArrayInputStream;
import java.awt.image.BufferedImage;
import javax.imageio.ImageIO;
import java.util.concurrent.atomic.AtomicInteger;

// Uses exactly the same framing, TLS and QR parser as the APK.
public final class PairTest {
    public static void main(String[] args) throws Exception {
        Link link = Link.parse(args[0]);
        int rounds=args.length>1 ? Integer.parseInt(args[1]) : 2;
        for(int pass=0;pass<rounds;pass++){
            AtomicInteger frames=new AtomicInteger();
            AtomicInteger packets=new AtomicInteger(),samples=new AtomicInteger();
            if(pass==1)link.fingerprint=null;
            Wire w=new Wire(link);
            try {
                w.receive(id -> args[0].substring(args[0].length()-64).startsWith(id),new Wire.Sink(){
                    @Override public boolean video(byte[] frame,int n) throws java.io.IOException {
                        BufferedImage image=ImageIO.read(new ByteArrayInputStream(frame,0,n));
                        if(image==null || image.getWidth()<100 || image.getHeight()<100)throw new AssertionError("JPEG");
                        if(frames.incrementAndGet()==20)w.close();
                        return true;
                    }
                    @Override public void audio(byte[] block,int len){
                        int rate=java.nio.ByteBuffer.wrap(block).getInt();
                        int n=(len-4)/4;
                        if(rate!=48000 || n<1 || n>2400)throw new AssertionError("Audio format");
                        int phase=frames.get()%4;
                        if(phase==1 || phase==3 || (phase==2 && n!=960))throw new AssertionError("Empty callback leaked");
                        packets.incrementAndGet();
                        samples.addAndGet(n);
                    }
                });
            }catch(java.io.IOException e){ if(frames.get()!=20)throw e; }
            if(frames.get()!=20)throw new AssertionError("missing frame");
            if(packets.get()!=13 || samples.get()!=16320)throw new AssertionError("Unexpected audio count");
            System.out.println("Java receiver: 20 JPEGs, 13 audio packets, 16320 stereo frames OK, pass "+pass);
            Thread.sleep(800);
        }
    }
}
