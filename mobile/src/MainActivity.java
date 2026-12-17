package org.easydesk.community;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.content.*;
import android.graphics.Color;
import android.content.pm.ActivityInfo;
import android.content.res.Configuration;
import android.net.Uri;
import android.os.*;
import android.util.Base64;
import android.view.*;
import android.webkit.*;
import android.widget.*;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.*;
import java.util.concurrent.*;
import javax.net.ssl.*;
import org.json.*;

public final class MainActivity extends Activity {
    static final String ORIGIN="https://appassets.androidplatform.net/";
    static final String PAGE=ORIGIN+"index.html";
    private WebView web;
    private FrameLayout root;
    private final ExecutorService pool=Executors.newFixedThreadPool(4);
    private volatile boolean gone;
    private DeviceLogin deviceLogin;
    private String hostId;
    private String lastPin;
    private SSLSocketFactory factory;
    private boolean immersive;
    private int beforeFull=ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED;
    @Override @SuppressLint("SetJavaScriptEnabled")
    protected void onCreate(Bundle state){
        super.onCreate(state);
        try(BufferedReader in=new BufferedReader(new InputStreamReader(getAssets().open("host.id"),StandardCharsets.US_ASCII))){
            hostId=in.readLine().trim();
        }catch(Exception ex){hostId="";}

        deviceLogin=new DeviceLogin(this,hostId);
        root=new FrameLayout(this);
        root.setBackgroundColor(Color.rgb(243,246,252));
        if(Build.VERSION.SDK_INT>=30) {
            getWindow().setDecorFitsSystemWindows(false);
            root.setOnApplyWindowInsetsListener((view,insets)->{
                int mask=WindowInsets.Type.ime()|WindowInsets.Type.displayCutout();
                if(!immersive)mask|=WindowInsets.Type.systemBars();
                android.graphics.Insets bar=insets.getInsets(mask);
                view.setPadding(bar.left,bar.top,bar.right,bar.bottom);
                return insets;
            });
        }
        web=new WebView(this);root.addView(web,new FrameLayout.LayoutParams(-1,-1));setContentView(root);
        web.setBackgroundColor(Color.rgb(243,246,252));
        web.setOverScrollMode(View.OVER_SCROLL_NEVER);
        WebSettings cfg=web.getSettings();
        cfg.setJavaScriptEnabled(true);
        cfg.setDomStorageEnabled(true);
        cfg.setAllowFileAccess(false);
        cfg.setAllowContentAccess(false);
        cfg.setSupportMultipleWindows(false);
        cfg.setJavaScriptCanOpenWindowsAutomatically(false);
        cfg.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        cfg.setGeolocationEnabled(false);
        cfg.setTextZoom(100);
        cfg.setCacheMode(WebSettings.LOAD_NO_CACHE);
        web.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        web.setWebViewClient(new WebViewClient(){
            @Override public boolean shouldOverrideUrlLoading(WebView view,WebResourceRequest request){return true;}
            @Override public WebResourceResponse shouldInterceptRequest(WebView view,WebResourceRequest request){
                Uri uri=request.getUrl();
                String url=uri.toString();
                if(url.startsWith(ORIGIN)){
                    String name=url.substring(ORIGIN.length());
                    if(name.matches("[a-z0-9.\\-]+")&&name.indexOf("..")<0)try {
                        String mime=name.endsWith(".css")?"text/css":name.endsWith(".js")?"text/javascript":name.endsWith(".svg")?"image/svg+xml":"text/html";
                        WebResourceResponse res=new WebResourceResponse(mime,"UTF-8",getAssets().open(name));
                        java.util.Map<String,String> headers=new java.util.HashMap<>();
                        headers.put("Content-Security-Policy","default-src 'self'; connect-src 'self' https://0.peerjs.com wss://0.peerjs.com; img-src 'self' blob:; script-src 'self'; style-src 'self' 'unsafe-inline'; frame-src 'none'; form-action 'none'; base-uri 'none'");
                        headers.put("X-Content-Type-Options","nosniff");
                        headers.put("Cache-Control","no-store");
                        res.setResponseHeaders(headers);return res;
                    } catch(IOException ignored){}
                }
                if(!request.isForMainFrame()&&"https".equals(uri.getScheme())&&"0.peerjs.com".equals(uri.getHost()))return null;
                return new WebResourceResponse("text/plain","UTF-8",403,"Forbidden",null,new ByteArrayInputStream(new byte[0]));
            }
        });
        web.setWebChromeClient(new WebChromeClient(){
            @Override public void onPermissionRequest(PermissionRequest req){req.deny();}
        });
        web.addJavascriptInterface(new NativeCalls(),"EasyMobile");
        web.loadUrl(PAGE);
    }
    @SuppressWarnings("deprecation")
    private void bars(){
        Window window=getWindow();
        if(Build.VERSION.SDK_INT>=30){
            WindowInsetsController c=window.getInsetsController();
            if(c!=null){
                if(immersive){
                    c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
                    c.hide(WindowInsets.Type.systemBars());
                }else c.show(WindowInsets.Type.systemBars());
            }
        }else{
            window.getDecorView().setSystemUiVisibility(immersive?
                View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION |
                View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION |
                View.SYSTEM_UI_FLAG_FULLSCREEN | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY:
                View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR | View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        }
        root.requestApplyInsets();
    }
    private void landscape(boolean on){
        if(immersive==on||gone)return;
        if(on)beforeFull=getRequestedOrientation();
        immersive=on;
        if(on)web.clearFocus();
        root.setBackgroundColor(on?Color.BLACK:Color.rgb(243,246,252));
        web.setKeepScreenOn(on);
        setRequestedOrientation(on?ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE:beforeFull);
        bars();
        root.postDelayed(()->{if(!gone && immersive==on)bars();},260);
    }
    @Override public void onConfigurationChanged(Configuration config){
        super.onConfigurationChanged(config);
        if(web!=null){
            bars();
            web.post(()->{if(!gone)web.evaluateJavascript("window.reflowDesk?.()",null);});
        }
    }
    @Override public void onWindowFocusChanged(boolean focused){
        super.onWindowFocusChanged(focused);
        if(focused&&immersive&&web!=null)bars();
    }
    private final class NativeCalls {
        @JavascriptInterface public void fullscreen(boolean active){
            runOnUiThread(()->{if(!gone&&PAGE.equals(web.getUrl()))landscape(active);});
        }
        @JavascriptInterface public void send(String message){
            if(gone||message==null||message.length()>180000)return;
            try{
                JSONObject object=new JSONObject(message);
                int id=object.getInt("id");
                String op=object.optString("op");
                if(op.equals("confirmTemporary")){
                    JSONObject a=new JSONObject(object.getString("body"));
                    runOnUiThread(()->confirmTemporary(id,a));return;
                }
                if(op.matches("savedDevice|newDevice|deviceProof|acceptLogin|forgetDevice")){
                    pool.execute(()->{
                        try{reply(id,deviceLogin.handle(object));}
                        catch(Exception ex){reply(id,record("error",true));}
                    });
                    return;
                }
                if(op.equals("identity")){reply(id,record("pin",hostId));return;}
                if(op.equals("discover")){
                    pool.execute(()->reply(id,record("url",discover())));
                    return;
                }
                if(!hostId.equals(object.optString("pin"))){reply(id,record("status",403));return;}
                pool.execute(()->{
                    try{reply(id,request(object));}
                    catch(Exception ex){reply(id,record("status",599));}
                });
            }catch(Exception ignored){}
        }
    }
    private void confirmTemporary(int id,JSONObject info){
        if(gone||!PAGE.equals(web.getUrl())||isFinishing())return;
        String mode=info.optBoolean("control")?"允许操作键盘、鼠标和查看整个桌面":"仅观看整个桌面";
        new android.app.AlertDialog.Builder(this)
            .setTitle("确认是你发起的网吧登录")
            .setMessage("请核对网吧屏幕上的文字\n"+info.optString("words")+"\n\n网吧设备："+info.optString("label")+
                "\n允许访问 "+(info.optJSONArray("targets")==null?0:info.optJSONArray("targets").length())+" 台电脑\n"+info.optString("machine")+
                "\n\n权限："+mode+"\n本次访问不限时，可在手机上逐台撤销或全部结束。\n\n请勿替他人授权，离开网吧前请结束授权。")
            .setNegativeButton("取消",(d,w)->reply(id,record("cancel",true)))
            .setOnCancelListener(d->reply(id,record("cancel",true)))
            .setPositiveButton("确认本次访问",(d,w)->pool.execute(()->{
                try{reply(id,deviceLogin.authorize(info));}
                catch(Exception ex){reply(id,record("error",true));}
            })).show();
    }
    private static JSONObject record(String key,Object value){
        try{return new JSONObject().put(key,value);}catch(JSONException e){throw new IllegalArgumentException(e);}
    }
    void reply(int id,JSONObject data){
        if(gone)return;
        final String json;
        try{json=new JSONObject().put("id",id).put("value",data).toString();}
        catch(JSONException ignored){return;}
        runOnUiThread(()->{
            if(!gone&&PAGE.equals(web.getUrl()))web.evaluateJavascript("window.nativeReply("+json+");",null);
        });
    }
    private synchronized SSLSocketFactory pinned(String pin)throws Exception {
        if(pin.equals(lastPin)&&factory!=null)return factory;
        if(!pin.matches("[A-Za-z0-9_-]{43}"))throw new CertificateException();
        final byte[] digest=Base64.decode(pin,Base64.NO_WRAP|Base64.NO_PADDING|Base64.URL_SAFE);
        X509TrustManager check=new X509TrustManager(){
            public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
            public void checkClientTrusted(X509Certificate[] chain,String type)throws CertificateException{throw new CertificateException();}
            public void checkServerTrusted(X509Certificate[] chain,String type)throws CertificateException{
                if(chain==null||chain.length==0)throw new CertificateException();
                chain[0].checkValidity();
                try{
                    byte[] spki=MessageDigest.getInstance("SHA-256").digest(chain[0].getPublicKey().getEncoded());
                    if(!MessageDigest.isEqual(digest,spki))throw new CertificateException("Host key changed");
                }catch(NoSuchAlgorithmException e){throw new CertificateException(e);}
            }
        };
        SSLContext context=SSLContext.getInstance("TLS");
        context.init(null,new TrustManager[]{check},new SecureRandom());
        factory=context.getSocketFactory();lastPin=pin;
        return factory;
    }
    JSONObject request(JSONObject q)throws Exception {
        String base=q.getString("url"),op=q.getString("op"),token=q.optString("token"),body=q.optString("body","{}");
        if(!base.matches("https://[0-9.]+:[0-9]{4,5}")||!op.matches("ping|login|signup|challenge|resume|forget|approvals|approve|reject|frame|input|displays|logout|devices|remote")||
          !token.matches("[A-F0-9]{0,64}")||body.length()>32768)throw new IOException();
        URL endpoint=new URL(base+"/api/"+op);
        InetAddress dest=InetAddress.getByName(endpoint.getHost());
        if(!dest.isSiteLocalAddress())throw new IOException();
        HttpsURLConnection c=(HttpsURLConnection)endpoint.openConnection(Proxy.NO_PROXY);
        c.setSSLSocketFactory(pinned(q.getString("pin")));
        c.setInstanceFollowRedirects(false);
        c.setConnectTimeout(op.equals("ping")?1800:5000);
        c.setReadTimeout(op.equals("ping")?2600:10500);
        c.setUseCaches(false);
        c.setRequestMethod("POST");c.setDoOutput(true);
        c.setRequestProperty("Origin",base);
        c.setRequestProperty("Content-Type","application/json; charset=utf-8");
        if(!token.isEmpty())c.setRequestProperty("Authorization","Bearer "+token);
        byte[] payload=body.getBytes(StandardCharsets.UTF_8);
        c.setFixedLengthStreamingMode(payload.length);
        try{
            try(OutputStream out=c.getOutputStream()){out.write(payload);}
            int status=c.getResponseCode();
            String frame=c.getHeaderField("X-Frame");
            JSONObject result=record("status",status);
            if(frame!=null)result.put("frame",frame);
            if(status==200){
                ByteArrayOutputStream bytes=new ByteArrayOutputStream();
                try(InputStream in=c.getInputStream()){
                    byte[] buf=new byte[16384];
                    for(int n;(n=in.read(buf))!=-1;){
                        if(bytes.size()+n>12582912)throw new IOException();
                        bytes.write(buf,0,n);
                    }
                }
                result.put("data",Base64.encodeToString(bytes.toByteArray(),Base64.NO_WRAP));
            }
            return result;
        }finally{c.disconnect();}
    }
    private String discover(){
        if(hostId.length()!=43)return "";
        try(DatagramSocket socket=new DatagramSocket()){
            socket.setBroadcast(true);
            String nonce=java.util.UUID.randomUUID().toString().replace("-","").substring(0,16);
            byte[] hello=("ED3?"+hostId.substring(0,16)+"/"+nonce).getBytes(StandardCharsets.US_ASCII);
            String prefix="ED3!"+nonce+"/";
            socket.send(new DatagramPacket(hello,hello.length,InetAddress.getByName("255.255.255.255"),47537));
            long until=SystemClock.elapsedRealtime()+850;
            while(SystemClock.elapsedRealtime()<until){
                socket.setSoTimeout((int)Math.max(1,until-SystemClock.elapsedRealtime()));
                DatagramPacket packet=new DatagramPacket(new byte[64],64);
                socket.receive(packet);
                if(packet.getPort()!=47537||!packet.getAddress().isSiteLocalAddress())continue;
                String text=new String(packet.getData(),0,packet.getLength(),StandardCharsets.US_ASCII);
                if(!text.startsWith(prefix))continue;
                int port=Integer.parseInt(text.substring(prefix.length()));
                if(port>=1024&&port<=65535)return "https://"+packet.getAddress().getHostAddress()+":"+port;
            }
        }catch(Exception ignored){}
        return "";
    }
    @Override public void onBackPressed(){
        if(immersive){
            web.evaluateJavascript("window.phoneBack?.()",v->{if(!"true".equals(v))landscape(false);});
            return;
        }
        web.evaluateJavascript("window.appBack && window.appBack()",result->{if(!"true".equals(result))finish();});
    }
    @Override protected void onPause(){
        if(web!=null)web.evaluateJavascript("window.phoneTools?.suspend()",null);
        super.onPause();web.onPause();
    }
    @Override protected void onResume(){super.onResume();if(web!=null){web.onResume();if(immersive)bars();web.evaluateJavascript("window.edWake?.()",null);}}
    @Override protected void onDestroy(){
        gone=true;pool.shutdownNow();
        web.removeJavascriptInterface("EasyMobile");web.destroy();super.onDestroy();
    }
}
