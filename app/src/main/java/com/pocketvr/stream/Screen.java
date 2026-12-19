package com.pocketvr.stream;

import android.content.Context;
import android.graphics.*;
import android.view.SurfaceView;
import android.view.SurfaceHolder;

final class Screen extends SurfaceView implements SurfaceHolder.Callback {
    private static final int GRID=22;
    private final Paint paint=new Paint(Paint.FILTER_BITMAP_FLAG);
    private final float[] mesh=new float[(GRID+1)*(GRID+1)*2];
    private final RectF rect=new RectF();
    private final BitmapFactory.Options opts=new BitmapFactory.Options();
    private final BitmapFactory.Options bounds=new BitmapFactory.Options();
    private Bitmap frame;
    private volatile boolean ready;
    private volatile int[] prefs;
    Screen(Context ctx,int[] initial){
        super(ctx);
        prefs=initial.clone();
        opts.inMutable=true;
        opts.inPreferredConfig=Bitmap.Config.ARGB_8888;
        bounds.inJustDecodeBounds=true;
        getHolder().addCallback(this);
    }
    void adjust(int[] values){prefs=values.clone();}
    @Override public void surfaceCreated(SurfaceHolder h){ready=true;}
    @Override public void surfaceChanged(SurfaceHolder h,int f,int w,int hgt){ready=true;}
    @Override public void surfaceDestroyed(SurfaceHolder h){ready=false;}
    // Called on the receiver thread. lockCanvas() copies pixels synchronously
    // into the surface, allowing reuse of the JPEG decode buffer next frame.
    boolean drawFrame(byte[] data,int len) throws java.io.IOException {
        if(!ready)return false;
        BitmapFactory.decodeByteArray(data,0,len,bounds);
        int bw=bounds.outWidth,bh=bounds.outHeight;
        if(bw<2||bh<2||bw>1920||bh>1080)throw new java.io.IOException("Неподдерживаемый размер кадра");
        opts.inBitmap=frame!=null && frame.getWidth()==bw && frame.getHeight()==bh ? frame : null;
        try{frame=BitmapFactory.decodeByteArray(data,0,len,opts);}
        catch(IllegalArgumentException ex){opts.inBitmap=null;frame=BitmapFactory.decodeByteArray(data,0,len,opts);}
        if(frame==null)throw new java.io.IOException("Ошибка декодирования JPEG");
        SurfaceHolder h=getHolder();
        Canvas c=h.lockCanvas();
        if(c==null)return false;
        try {
            c.drawColor(Color.BLACK);
            int[] p=prefs;
            int eyes=p[4]==0?2:1, w=c.getWidth()/eyes, ht=c.getHeight();
            float fit=Math.min((float)w/bw,(float)ht/bh)*p[0]/100f;
            float dx=bw*fit/2,dy=bh*fit/2;
            for(int i=0;i<eyes;i++){
                c.save();
                c.clipRect(i*w,0,(i+1)*w,ht);
                float x=(i+.5f)*w+(eyes==1?0:(i==0?1:-1)*w*(100-p[1])/200f);
                float y=ht*(.5f-p[2]/100f);
                if(p[3]==0){
                    rect.set(x-dx,y-dy,x+dx,y+dy);
                    c.drawBitmap(frame,null,rect,paint);
                }else{
                    int k=0;
                    for(int a=0;a<=GRID;a++)for(int b=0;b<=GRID;b++){
                        float u=(2f*b/GRID-1)*dx, v=(2f*a/GRID-1)*dy;
                        float f=1+p[3]*.01f*(u*u+v*v)/(dx*dx+dy*dy);
                        mesh[k++]=x+u/f;mesh[k++]=y+v/f;
                    }
                    c.drawBitmapMesh(frame,GRID,GRID,mesh,0,null,0,paint);
                }
                c.restore();
            }
        }finally{h.unlockCanvasAndPost(c);}
        return true;
    }
}
