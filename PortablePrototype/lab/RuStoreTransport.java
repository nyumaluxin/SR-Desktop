import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import javax.net.ssl.HttpsURLConnection;

// Only the parent receives the response. Never print a URL or an exception.
public final class RuStoreTransport {
    public static void main(String[] args) {
        try {
            String mode=args[0];
            String api="https://backapi.rustore.ru/applicationData/";
            boolean file=mode.equals("file"), info=mode.equals("info");
            URI uri;
            if(file) {
                byte[] raw=System.in.readNBytes(8193);
                if(raw.length>8192) throw new IOException();
                uri=URI.create(new String(raw,StandardCharsets.UTF_8));
                if(!"https".equals(uri.getScheme()) || !"static-m.rustore.ru".equals(uri.getHost())
                   || uri.getRawUserInfo()!=null || uri.getFragment()!=null
                   || (uri.getPort()!=-1 && uri.getPort()!=443)) throw new IOException();
            } else uri=URI.create(api+(info?"overallInfo/ru.yandex.smartreserve":"download-link"));
            HttpsURLConnection c=(HttpsURLConnection)uri.toURL().openConnection(Proxy.NO_PROXY);
            c.setInstanceFollowRedirects(false);
            c.setUseCaches(false);
            c.setConnectTimeout(10000);
            c.setReadTimeout(20000);
            c.setRequestProperty("ruStoreVerCode","1116001");
            c.setRequestProperty("User-Agent","SR-Desktop");
            if(!file && !info) {
                if(!mode.equals("first") && !mode.equals("update")) throw new IOException();
                byte[] data=("{\"appId\":2063712358,\"firstInstall\":"+mode.equals("first")+"}").getBytes(StandardCharsets.UTF_8);
                c.setRequestProperty("Content-Type","application/json; charset=utf-8");
                c.setDoOutput(true);
                c.setFixedLengthStreamingMode(data.length);
                try(OutputStream out=c.getOutputStream()) { out.write(data); }
            }
            if(c.getResponseCode()!=200) throw new IOException();
            try(InputStream in=c.getInputStream()) { in.transferTo(System.out); }
            if(System.out.checkError()) throw new IOException();
        } catch(Exception failure) { System.exit(1); }
    }
}
