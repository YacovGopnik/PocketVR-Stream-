package com.pocketvr.stream;

import android.app.AlertDialog;
import android.content.*;
import android.content.res.ColorStateList;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.os.*;
import android.text.*;
import android.view.*;
import android.view.inputmethod.*;
import android.widget.*;
import androidx.activity.ComponentActivity;
import androidx.activity.OnBackPressedCallback;
import androidx.activity.result.ActivityResultLauncher;
import com.journeyapps.barcodescanner.ScanContract;
import com.journeyapps.barcodescanner.ScanOptions;
import java.util.concurrent.ArrayBlockingQueue;

public final class MainActivity extends ComponentActivity implements Playback.Listener {
    static final int ALL=-1,AUTO=-2;
    static final int BG=0xff0c131e,CARD=0xff172232,FG=0xfff5f8ff,DIM=0xffb2c2d6,SEA=0xff66eec7;
    static final String[] NAMES={"Масштаб","Расстояние","Высота","Линзы"};
    static final int[] DEFAULTS={93,94,0,0,0}, MIN={45,64,-25,0}, MAX={160,128,25,40};
    final int[] p=DEFAULTS.clone();
    final TextView[] tabs=new TextView[4];
    final Handler handler=new Handler(Looper.getMainLooper());
    final Runnable hide=()->{ if(this.panel!=null)this.panel.setVisibility(View.GONE); };
    SharedPreferences settings;
    EditText address,pin;
    Screen screen;
    Playback player;
    LinearLayout wait;
    View panel;
    TextView message,info,value,sound,mono;
    SeekBar bar;
    AlertDialog verifyDialog;
    int selected;
    boolean live,autoHint;
    final ActivityResultLauncher<ScanOptions> scan=registerForActivityResult(new ScanContract(),r->{
        if(r.getContents()==null){
            if(player==null)home("Можно ввести IP и PIN вручную. Для сканера нужен доступ к камере.");
            return;
        }
        try{connect(Link.parse(r.getContents()));}
        catch(IllegalArgumentException ex){home(ex.getMessage());}
    });

    @Override public void onCreate(Bundle b){
        super.onCreate(b);
        settings=getSharedPreferences("vr",MODE_PRIVATE);
        for(int i=0;i<5;i++)p[i]=settings.getInt("o"+i,DEFAULTS[i]);
        Window w=getWindow();
        w.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        if(Build.VERSION.SDK_INT>=28){
            WindowManager.LayoutParams a=w.getAttributes();
            a.layoutInDisplayCutoutMode=WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
            w.setAttributes(a);
        }
        getOnBackPressedDispatcher().addCallback(this,new OnBackPressedCallback(true){
            @Override public void handleOnBackPressed(){
                if(player==null)finish();
                else if(panel!=null&&panel.getVisibility()==View.VISIBLE)toggle(false);
                else home("");
            }
        });
        home("");
    }
    void immersive(){
        if(Build.VERSION.SDK_INT>=30){
            getWindow().setDecorFitsSystemWindows(false);
            WindowInsetsController c=getWindow().getInsetsController();
            if(c!=null){
                c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
                c.hide(WindowInsets.Type.systemBars());
            }
        }else getWindow().getDecorView().setSystemUiVisibility(5894);
    }
    @Override public void onWindowFocusChanged(boolean focused){super.onWindowFocusChanged(focused);if(focused)immersive();}
    @Override public void onStop(){
        if(player!=null)home("Показ остановлен, пока приложение было свёрнуто.");
        super.onStop();
    }
    @Override public void onDestroy(){release();super.onDestroy();}
    void release(){
        if(player!=null){player.end();player=null;}
        if(verifyDialog!=null){verifyDialog.dismiss();verifyDialog=null;}
        handler.removeCallbacks(hide);screen=null;panel=null;live=false;
    }
    void home(String reason){
        release();
        ScrollView scroll=new ScrollView(this);
        scroll.setBackgroundColor(BG);
        scroll.setFillViewport(true);
        LinearLayout outer=stack(false);
        outer.setPadding(dp(26),dp(12),dp(26),dp(12));
        int width=Math.min(790,getResources().getConfiguration().screenWidthDp-55);
        LinearLayout body=stack(false);
        LinearLayout header=stack(true);
        ImageView icon=new ImageView(this);
        icon.setImageResource(R.drawable.pocket);
        header.addView(icon,dp(45),dp(45));
        header.addView(new Space(this),dp(12),1);
        header.addView(text("Pocket VR",25,FG,true));
        header.addView(new Space(this),weight(1));
        header.addView(text("DIRECT   /   1.0",13,SEA,true));
        body.addView(header,ALL,dp(50));
        body.addView(new Space(this),1,dp(12));
        LinearLayout cards=stack(true);
        LinearLayout one=stack(false), two=stack(false);
        for(LinearLayout box:new LinearLayout[]{one,two}){
            box.setBackground(bg(CARD,20));box.setPadding(dp(14),dp(12),dp(14),dp(14));
        }
        one.addView(text("По QR-коду",18,FG,true),ALL,dp(32));
        TextView tip=text("Запусти показ на ПК.\nНаведи камеру телефона\nна код в окне Pocket VR.",14,DIM,false);
        tip.setLineSpacing(dp(2),1);
        one.addView(tip,ALL,dp(102));
        one.addView(button("Сканировать QR",SEA,v->scan.launch(new ScanOptions()
            .setDesiredBarcodeFormats(ScanOptions.QR_CODE).setOrientationLocked(false)
            .setBeepEnabled(false).setBarcodeImageEnabled(false).setPrompt("Наведи камеру на QR-код компьютера"))),ALL,dp(46));
        two.addView(text("Вручную",18,FG,true),ALL,dp(32));
        address=field("IP компьютера",false);pin=field("PIN из 8 цифр",true);
        address.setText(settings.getString("ip",""));
        address.setImeOptions(EditorInfo.IME_ACTION_NEXT|EditorInfo.IME_FLAG_NO_EXTRACT_UI);
        pin.setImeOptions(EditorInfo.IME_ACTION_GO|EditorInfo.IME_FLAG_NO_EXTRACT_UI);
        pin.setOnEditorActionListener((v,a,e)->{if(a==EditorInfo.IME_ACTION_GO){manual();return true;}return false;});
        two.addView(address,ALL,dp(44));two.addView(new Space(this),1,dp(4));
        two.addView(pin,ALL,dp(44));two.addView(new Space(this),1,dp(10));
        two.addView(button("Подключиться",0xff30445c,v->manual()),ALL,dp(46));
        cards.addView(one,weight(AUTO));cards.addView(new Space(this),dp(14),1);cards.addView(two,weight(AUTO));
        body.addView(cards,ALL,AUTO);
        TextView note=text(reason.isEmpty()?"Подключи телефон и ПК к одному роутеру. Нужна программа для Windows 1.0.":reason,14,reason.isEmpty()?DIM:0xffffb49d,false);
        note.setPadding(0,dp(11),0,dp(5));
        body.addView(note,ALL,AUTO);
        outer.addView(body,dp(Math.max(320,width)),AUTO);scroll.addView(outer,ALL,AUTO);
        setContentView(scroll);
        outer.setFocusableInTouchMode(true);outer.requestFocus();immersive();
    }
    void manual(){
        try{connect(new Link(address.getText().toString(),pin.getText().toString(),null));}
        catch(IllegalArgumentException e){Toast.makeText(this,e.getMessage(),Toast.LENGTH_LONG).show();}
    }
    void connect(Link link){
        release();
        if(getCurrentFocus()!=null)((InputMethodManager)getSystemService(INPUT_METHOD_SERVICE)).hideSoftInputFromWindow(getCurrentFocus().getWindowToken(),0);
        settings.edit().putString("ip",link.ip).apply();
        FrameLayout root=new FrameLayout(this);
        root.setBackgroundColor(Color.BLACK);
        screen=new Screen(this,p);root.addView(screen,ALL,ALL);
        screen.setOnClickListener(v->{if(live)toggle(panel.getVisibility()!=View.VISIBLE);});
        panel=controls();panel.setVisibility(View.GONE);root.addView(panel,ALL,ALL);
        wait=stack(false);wait.setBackgroundColor(0xff0c131e);
        wait.setClickable(true);wait.setPadding(dp(36),dp(8),dp(36),dp(8));
        wait.addView(text("Pocket VR   /   "+link.ip,21,SEA,true),ALL,dp(45));
        message=text("Соединяюсь с компьютером…",16,FG,false);
        wait.addView(message,ALL,dp(96));
        wait.addView(button("Отмена",CARD,v->home("")),dp(170),dp(46));
        root.addView(wait,ALL,ALL);
        setContentView(root);immersive();autoHint=true;
        player=new Playback(link,screen,this,settings.getBoolean("sound",true));
        player.start();
    }
    @Override public void verify(Playback source,String shortCode,ArrayBlockingQueue<Boolean> reply){
        runOnUiThread(()->{
            if(player!=source)return;
            verifyDialog=new AlertDialog.Builder(this).setTitle("Проверка ПК    "+shortCode)
                .setMessage("Сравни эти 8 символов со строкой «Проверка ПК» под PIN. Продолжай, только если они совпадают.")
                .setPositiveButton("Совпадают",(d,i)->reply.offer(true))
                .setNegativeButton("Отмена",(d,i)->reply.offer(false))
                .setOnCancelListener(d->reply.offer(false)).show();
        });
    }
    @Override public void state(Playback source,boolean show,String desc){
        runOnUiThread(()->{
            if(player!=source)return;
            live=show;
            wait.setVisibility(show?View.GONE:View.VISIBLE);
            if(!show){panel.setVisibility(View.GONE);message.setText(desc);return;}
            info.setText(desc);
            if(autoHint){autoHint=false;toggle(true);handler.postDelayed(hide,3200);}
        });
    }
    @Override public void exit(Playback source,String why){runOnUiThread(()->{if(player==source)home(why);});}

    View controls(){
        FrameLayout root=new FrameLayout(this);
        root.setPadding(dp(25),dp(10),dp(25),dp(10));
        root.setOnClickListener(v->toggle(false));
        LinearLayout row=stack(true);row.setBackground(bg(0xed132132,16));row.setPadding(dp(6),dp(4),dp(6),dp(4));
        info=text("Подключение",13,FG,true);row.addView(info,weight(dp(41)));
        mono=button("",CARD,v->{p[4]=1-p[4];update();});
        sound=button("",CARD,v->{
            player.sound=!player.sound;
            settings.edit().putBoolean("sound",player.sound).apply();update();
        });
        row.addView(mono,dp(88),dp(41));row.addView(sound,dp(92),dp(41));
        row.addView(button("Выйти",0xff603b41,v->home("")),dp(82),dp(41));
        root.addView(row,new FrameLayout.LayoutParams(ALL,AUTO,Gravity.TOP));
        LinearLayout box=stack(false);box.setBackground(bg(0xed132132,18));
        box.setClickable(true);box.setPadding(dp(5),dp(5),dp(5),dp(3));
        LinearLayout choices=stack(true);
        for(int i=0;i<4;i++){
            int index=i;
            tabs[i]=text(NAMES[i],14,FG,true);
            tabs[i].setOnClickListener(v->{selected=index;handler.removeCallbacks(hide);refresh();});
            choices.addView(tabs[i],new LinearLayout.LayoutParams(0,dp(40),i==1?1.32f:1));
        }
        choices.addView(button("Сброс",CARD,v->{System.arraycopy(DEFAULTS,0,p,0,p.length);update();}),dp(74),dp(40));
        box.addView(choices,ALL,AUTO);
        LinearLayout line=stack(true);
        bar=new SeekBar(this);
        bar.setProgressTintList(ColorStateList.valueOf(SEA));
        bar.setThumbTintList(ColorStateList.valueOf(SEA));
        bar.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener(){
            @Override public void onProgressChanged(SeekBar s,int progress,boolean user){if(user){p[selected]=progress+MIN[selected];update();}}
            @Override public void onStartTrackingTouch(SeekBar s){handler.removeCallbacks(hide);}
            @Override public void onStopTrackingTouch(SeekBar s){}
        });
        value=text("",15,FG,true);
        line.addView(button("−",CARD,v->step(-1)),dp(42),dp(42));
        line.addView(bar,weight(dp(44)));
        line.addView(button("+",CARD,v->step(1)),dp(42),dp(42));
        line.addView(value,dp(64),dp(44));
        line.addView(button("Готово",SEA,v->toggle(false)),dp(83),dp(40));
        box.addView(line,ALL,AUTO);root.addView(box,new FrameLayout.LayoutParams(ALL,AUTO,Gravity.BOTTOM));
        return root;
    }
    void toggle(boolean visible){
        handler.removeCallbacks(hide);
        panel.setVisibility(visible?View.VISIBLE:View.GONE);
        if(visible)refresh();else immersive();
    }
    void step(int n){p[selected]=Math.max(MIN[selected],Math.min(MAX[selected],p[selected]+n));update();}
    void update(){
        handler.removeCallbacks(hide);
        screen.adjust(p);
        SharedPreferences.Editor e=settings.edit();
        for(int i=0;i<p.length;i++)e.putInt("o"+i,p[i]);
        e.apply();refresh();
    }
    void refresh(){
        for(int i=0;i<4;i++){
            tabs[i].setBackground(bg(i==selected?SEA:Color.TRANSPARENT,13));
            tabs[i].setTextColor(i==selected?BG:FG);
        }
        bar.setMax(MAX[selected]-MIN[selected]);bar.setProgress(p[selected]-MIN[selected]);
        value.setText(p[selected]+"%");
        sound.setText(player.sound?"Звук вкл":"Звук выкл");
        mono.setText(p[4]==0?"1 экран":"VR");
    }
    int dp(int n){return Math.round(n*getResources().getDisplayMetrics().density);}
    GradientDrawable bg(int color,int r){GradientDrawable shape=new GradientDrawable();shape.setColor(color);shape.setCornerRadius(dp(r));return shape;}
    LinearLayout.LayoutParams weight(int height){return new LinearLayout.LayoutParams(0,height,1);}
    LinearLayout stack(boolean horiz){
        LinearLayout v=new LinearLayout(this);v.setGravity(Gravity.CENTER);
        v.setOrientation(horiz?LinearLayout.HORIZONTAL:LinearLayout.VERTICAL);return v;
    }
    TextView text(String str,int size,int color,boolean bold){
        TextView t=new TextView(this);t.setText(str);t.setGravity(Gravity.CENTER);
        t.setTextColor(color);t.setTextSize(size);if(bold)t.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));
        return t;
    }
    TextView button(String str,int color,View.OnClickListener tap){
        TextView t=text(str,15,color==SEA?BG:FG,true);t.setOnClickListener(tap);
        t.setBackground(bg(color,13));t.setFocusable(true);return t;
    }
    EditText field(String hint,boolean secret){
        EditText e=new EditText(this);
        e.setSingleLine(true);e.setTextColor(FG);e.setTextSize(16);e.setHint(hint);e.setHintTextColor(DIM);
        e.setInputType(secret?InputType.TYPE_CLASS_NUMBER|InputType.TYPE_NUMBER_VARIATION_PASSWORD:InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_URI);
        e.setFilters(new InputFilter[]{new InputFilter.LengthFilter(secret?9:22)});
        e.setBackground(bg(BG,10));e.setPadding(dp(12),0,dp(12),0);
        return e;
    }
}
