"""Paths and isolated environment for the desktop runtime."""
import ctypes
import hashlib
import os
import tempfile
from pathlib import Path
import subprocess
import zipfile

BASE = Path(__file__).resolve().parents[1] / "build" / "winapk-081"
PACKAGE = "ru.yandex.smartreserve"


def checked(path, root):
    path.resolve(strict=True).relative_to(root)
    if path.resolve() != path or not path.is_file():
        raise ValueError("Недопустимый путь тестового файла")
    return path


def selected(profile):
    record = profile / "installer-of-record.properties"
    if not record.exists():
        return None
    checked(record, profile)
    if record.stat().st_size > 65536:
        raise ValueError("Слишком большой список установок")
    if PACKAGE + "=ru.vk.store" not in record.read_text("latin1").splitlines():
        return None
    matches = []
    for entry in (profile / "library").glob("*.package"):
        checked(entry, profile)
        if entry.stat().st_size <= 4096 and entry.read_bytes().splitlines()[:1] == [PACKAGE.encode()]:
            for suffix in (".apk", ".apks", ".apkm", ".xapk"):
                app = entry.with_suffix(suffix)
                if app.exists():
                    matches.append(checked(app, profile))
    if len(matches) != 1:
        raise ValueError("Не удалось однозначно определить установку СмартРезерва")
    return matches[0]


def runtime_path(profile):
    # AOT repeats the library name twice below .aot-tmp. Use an existing
    # Windows short name only when it identifies the exact same directory.
    buf = ctypes.create_unicode_buffer(32768)
    count = ctypes.windll.kernel32.GetShortPathNameW(str(profile), buf, len(buf))
    if 0 < count < len(str(profile)) and Path(buf.value).samefile(profile):
        return Path(buf.value)
    return profile


def launch_env(profile, store):
    env = {k: v for k, v in os.environ.items()
           if not k.upper().startswith(("MACAPK_", "WINAPK_"))
           and "PROXY" not in k.upper() and k.upper() not in {
               "SSL_CERT_FILE", "SSL_CERT_DIR", "CURL_CA_BUNDLE", "REQUESTS_CA_BUNDLE",
               "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS"}}
    env.update(LOCALAPPDATA=str(profile.parent), MACAPK_USER_FOLDERS="0", SR_WINAPK_TRIAL="1")
    if store:
        root = profile.parent.parent
        with zipfile.ZipFile(root / "RuStore.apk") as apk:
            cert = apk.read("res/h21.der")
        if hashlib.sha256(cert).hexdigest() != "d26d2d0231b7c39f92cc738512ba54103519e4405d68b5bd703e9788ca8ecf31":
            raise ValueError("Неизвестный корневой сертификат магазина")
        keytool = checked(BASE / "jdk/jdk-21.0.13.1+2/bin/keytool.exe", BASE)
        with tempfile.TemporaryDirectory(dir=root) as tmp:
            trust = Path(tmp) / "rustore.jks"
            trust.write_bytes((root / "Win.apk/jre/lib/security/cacerts").read_bytes())
            subprocess.run([keytool, "-importcert", "-noprompt", "-alias", "rustore-root",
                            "-keystore", trust, "-storepass", "changeit"], input=cert, env=env,
                           check=True, timeout=20)
            target = root / "rustore.jks"
            if target.resolve() != target:
                raise ValueError("Неверный путь хранилища")
            trust.replace(target)
        env["JAVA_TOOL_OPTIONS"] = ("-Djavax.net.ssl.trustStore=rustore.jks "
                                    "-Djavax.net.ssl.trustStoreType=JKS "
                                    "-Djavax.net.ssl.trustStorePassword=changeit")
    return env
