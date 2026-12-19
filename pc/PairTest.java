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
                    @Override public void audio(byte[] block,int len){}
                });
            }catch(java.io.IOException e){ if(frames.get()!=20)throw e; }
            if(frames.get()!=20)throw new AssertionError("missing frame");
            System.out.println("Java receiver: 20 JPEGs OK, pass "+pass);
            Thread.sleep(800);
        }
    }
}
