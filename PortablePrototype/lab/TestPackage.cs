using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

// Test-only reader. Loading as data never executes the native bootstrap.
public static class TestPackage {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr LoadLibraryExW(string path,IntPtr file,uint flags);
    [DllImport("kernel32.dll")] static extern IntPtr FindResourceW(IntPtr h,IntPtr id,IntPtr type);
    [DllImport("kernel32.dll")] static extern int SizeofResource(IntPtr h,IntPtr info);
    [DllImport("kernel32.dll")] static extern IntPtr LoadResource(IntPtr h,IntPtr info);
    [DllImport("kernel32.dll")] static extern IntPtr LockResource(IntPtr data);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr h);
    public static Assembly Open(string file) {
        var module=LoadLibraryExW(file,IntPtr.Zero,2);
        if(module==IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try {
            var info=FindResourceW(module,(IntPtr)101,(IntPtr)10);
            if(info==IntPtr.Zero) return Assembly.LoadFile(file);
            int size=SizeofResource(module,info);
            if(size<=0 || size>8*1024*1024) throw new InvalidDataException();
            var data=LockResource(LoadResource(module,info));
            if(data==IntPtr.Zero) throw new InvalidDataException();
            var bytes=new byte[size];
            Marshal.Copy(data,bytes,0,size);
            var asm=Assembly.Load(bytes);
            asm.GetType("Desktop",true).GetField("PackagePath",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,file);
            return asm;
        } finally {FreeLibrary(module);}
    }
    public static Stream Payload(Assembly asm) {
        return asm.GetManifestResourceStream("payload") ?? (Stream)Activator.CreateInstance(
            asm.GetType("Desktop",true).GetNestedType("PayloadStream",BindingFlags.NonPublic),true);
    }
}
