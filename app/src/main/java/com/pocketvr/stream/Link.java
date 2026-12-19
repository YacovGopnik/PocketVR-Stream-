package com.pocketvr.stream;

import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.io.*;

final class Link {
    final String ip, pin;
    volatile String fingerprint;
    private static final Pattern ENDPOINT=Pattern.compile("([0-9]{1,3}(?:\\.[0-9]{1,3}){3})(?::8765)?");
    private static final Pattern QR=Pattern.compile("pvr://([0-9.]+:8765)/([0-9]{8})/([a-fA-F0-9]{64})");
    Link(String address, String value, String hash) {
        Matcher m=ENDPOINT.matcher(address.trim());
        if(!m.matches()) throw new IllegalArgumentException("Введи адрес с экрана ПК, например 192.168.1.15");
        ip=m.group(1);
        String[] parts=ip.split("\\.");
        for(String s:parts) if(Integer.parseInt(s)>255 || (s.length()>1 && s.startsWith("0")))
            throw new IllegalArgumentException("Проверь цифры IP-адреса.");
        int a=Integer.parseInt(parts[0]),b=Integer.parseInt(parts[1]);
        if(!(a==10 || a==192&&b==168 || a==172&&b>=16&&b<=31 || a==100&&b>=64&&b<=127))
            throw new IllegalArgumentException("Укажи локальный IP компьютера.");
        pin=value.replace(" ","");
        if(!pin.matches("[0-9]{8}"))throw new IllegalArgumentException("Введи 8 цифр PIN с компьютера.");
        fingerprint=hash==null ? null : hash.toUpperCase(Locale.ROOT);
    }
    static Link parse(String raw){
        Matcher m=QR.matcher(raw.trim());
        if(!m.matches()) throw new IllegalArgumentException("Это другой QR. Нужен код из приложения Pocket VR для Windows 1.0.");
        return new Link(m.group(1),m.group(2),m.group(3));
    }
    static int length(int tag,int n) throws IOException {
        if((tag=='J'&&n>=4&&n<=4194304)||(tag=='A'&&n>=8&&n<=524288&&n%4==0))return n;
        throw new IOException("Недопустимый размер пакета");
    }
    static String response(InputStream in) throws IOException{
        StringBuilder s=new StringBuilder();
        while(s.length()<32){
            int c=in.read();
            if(c==10)return s.toString();
            if(c<32 || c>126)throw new IOException("Ответ ПК прервался");
            s.append((char)c);
        }
        throw new IOException("Неизвестный ответ ПК");
    }
}
