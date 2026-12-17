package org.easydesk.community;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.Build;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.spec.ECGenParameterSpec;
import java.security.spec.X509EncodedKeySpec;
import org.json.JSONObject;

final class DeviceLogin {
    private final String pin,alias;
    private final SharedPreferences preferences;
    private String nonce="";
    private static final String PROVIDER="AndroidKeyStore";
    DeviceLogin(Context app,String identity){
        pin=identity;
        alias="ed5."+identity;
        preferences=app.getSharedPreferences("devices",Context.MODE_PRIVATE);
    }
    private static byte[] hash(byte[] bytes)throws GeneralSecurityException{
        return MessageDigest.getInstance("SHA-256").digest(bytes);
    }
    private static String hex(byte[] data){
        String alphabet="0123456789ABCDEF";
        StringBuilder b=new StringBuilder();
        for(byte x:data)b.append(alphabet.charAt((x&255)>>>4)).append(alphabet.charAt(x&15));
        return b.toString();
    }
    private String newNonce(){
        byte[] bytes=new byte[32];new SecureRandom().nextBytes(bytes);return nonce=hex(bytes);
    }
    private boolean grant(JSONObject value,String id)throws Exception{
        if(nonce.isEmpty()||!id.equals(value.optString("id"))||!nonce.equals(value.optString("nonce")))return false;
        byte[] publicKey=Base64.decode(value.getString("key"),Base64.DEFAULT);
        String fingerprint=Base64.encodeToString(hash(publicKey),Base64.NO_WRAP|Base64.NO_PADDING|Base64.URL_SAFE);
        if(!pin.equals(fingerprint))return false;
        Signature verify=Signature.getInstance("SHA256withRSA");
        verify.initVerify(KeyFactory.getInstance("RSA").generatePublic(new X509EncodedKeySpec(publicKey)));
        String msg="EasyDesk-role-v5\n"+id+"\n"+nonce+"\n"+(value.getBoolean("owner")?"owner":"guest");
        verify.update(msg.getBytes(StandardCharsets.UTF_8));
        return verify.verify(Base64.decode(value.getString("signature"),Base64.DEFAULT));
    }
    synchronized JSONObject authorize(JSONObject a)throws Exception{
        KeyStore store=KeyStore.getInstance(PROVIDER);store.load(null);
        if(!preferences.getBoolean(alias,false)||!store.containsAlias(alias))throw new GeneralSecurityException();
        String id=a.getString("id");
        if(!id.matches("[0-9A-F]{64}"))throw new GeneralSecurityException();
        org.json.JSONArray supplied=a.getJSONArray("targets");
        java.util.TreeSet<String> targets=new java.util.TreeSet<>();
        for(int i=0;i<supplied.length();i++){
            String target=supplied.getString(i);
            if(!target.matches("main|[0-9a-f]{32}")||!targets.add(target))throw new GeneralSecurityException();
        }
        if(targets.isEmpty())throw new GeneralSecurityException();
        String text="EasyDesk-public-v6\n"+pin+"\n"+id+"\n"+String.join(",",targets)+"\n"+(a.getBoolean("control")?"control":"view");
        Signature sign=Signature.getInstance("SHA256withECDSA");
        sign.initSign((PrivateKey)store.getKey(alias,null));sign.update(text.getBytes(StandardCharsets.UTF_8));
        return new JSONObject().put("signature",Base64.encodeToString(sign.sign(),Base64.NO_WRAP));
    }
    synchronized JSONObject handle(JSONObject message)throws Exception{
        String op=message.getString("op");
        KeyStore keyStore=KeyStore.getInstance(PROVIDER);keyStore.load(null);
        if(op.equals("forgetDevice")){
            preferences.edit().remove(alias).commit();nonce="";
            if(keyStore.containsAlias(alias))keyStore.deleteEntry(alias);
            return new JSONObject().put("cleared",true);
        }
        if(op.equals("newDevice")&&!keyStore.containsAlias(alias)){
            KeyPairGenerator generator=KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC,PROVIDER);
            generator.initialize(new KeyGenParameterSpec.Builder(alias,KeyProperties.PURPOSE_SIGN)
                .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256).build());
            generator.generateKeyPair();
        }
        java.security.cert.Certificate certificate=keyStore.getCertificate(alias);
        if(certificate==null)return new JSONObject().put("saved",false);
        byte[] pub=certificate.getPublicKey().getEncoded();
        String id=hex(hash(pub));
        boolean saved=preferences.getBoolean(alias,false);
        if(op.equals("savedDevice"))return new JSONObject().put("saved",saved).put("device",id);
        if(op.equals("newDevice")){
            String label=Build.MODEL==null?"Android":Build.MODEL.replaceAll("\\p{Cntrl}","").trim();
            if(label.isEmpty())label="Android";
            if(label.length()>60)label=label.substring(0,60);
            return new JSONObject().put("key",Base64.encodeToString(pub,Base64.NO_WRAP))
                .put("nonce",newNonce()).put("platform","Android").put("label",label);
        }
        if(op.equals("deviceProof")&&saved){
            String prompt=message.getString("info");
            if(!prompt.matches("[A-F0-9]{64}"))throw new GeneralSecurityException();
            String msg="EasyDesk-login-v5\n"+pin+"\n"+id+"\n"+prompt+"\n"+newNonce();
            Signature signature=Signature.getInstance("SHA256withECDSA");
            signature.initSign((PrivateKey)keyStore.getKey(alias,null));
            signature.update(msg.getBytes(StandardCharsets.UTF_8));
            return new JSONObject().put("id",id).put("nonce",nonce).put("challenge",prompt)
                 .put("signature",Base64.encodeToString(signature.sign(),Base64.NO_WRAP));
        }
        if(op.equals("acceptLogin")){
            JSONObject value=new JSONObject(message.getString("body"));
            boolean ok=grant(value,id);
            nonce="";
            return new JSONObject().put("saved",ok&&(saved||preferences.edit().putBoolean(alias,true).commit()));
        }
        return new JSONObject().put("error",true);
    }
}
