package com.pocketvr.stream;

import java.io.*;
import org.junit.Test;
import static org.junit.Assert.*;

public class LinkTest {
    static final String hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    @Test public void qr(){
        Link x=Link.parse("pvr://192.168.3.15:8765/01234567/"+hash);
        assertEquals("192.168.3.15",x.ip);
        assertEquals("01234567",x.pin);
        assertEquals(hash,x.fingerprint);
        assertEquals(x.ip,new Link("192.168.3.15","0123 4567",null).ip);
    }
    @Test public void reject(){
        for(String s:new String[]{"192.168.1.1:8000","8.8.8.8","127.0.0.1","0.0.0.0","10.0.1.999","localhost","172.32.0.1","192.168.00.1"}){
            try{new Link(s,"01234567",null);fail(s);}catch(IllegalArgumentException expected){}
        }
        try{Link.parse("http://192.168.0.1:8765/?room=deadbeef");fail();}catch(IllegalArgumentException expected){}
    }
    @Test public void packets() throws Exception {
        assertEquals("OK",Link.response(new ByteArrayInputStream(new byte[]{79,75,10,74})));
        assertEquals(56000,Link.length('J',56000));
        assertEquals(1924,Link.length('A',1924));
        for(int[] arg:new int[][]{{'A',5},{'A',-1},{'J',0},{'J',4194305},{'X',100000}}){
            try{Link.length(arg[0],arg[1]);fail();}catch(IOException expected){}
        }
    }
}
