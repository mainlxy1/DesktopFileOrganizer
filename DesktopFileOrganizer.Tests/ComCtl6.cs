using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DesktopFileOrganizer.Tests;

internal static class ComCtl6
{
    [ModuleInitializer]
    internal static void Enable()
    {
        var path = Path.Combine(Path.GetTempPath(), "dfo-comctl6.manifest");
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
              <dependency>
                <dependentAssembly>
                  <assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls" version="6.0.0.0" processorArchitecture="*" publicKeyToken="6595b64144ccf1df" language="*" />
                </dependentAssembly>
              </dependency>
            </assembly>
            """);
        var info = new ActCtx { cbSize = Marshal.SizeOf<ActCtx>(), source = path };
        var context = CreateActCtx(ref info);
        if (context == new IntPtr(-1))
            return;
        ActivateActCtx(context, out _);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ActCtx
    {
        public int cbSize;
        public uint flags;
        public string source;
        public ushort processor;
        public ushort language;
        public string directory;
        public string resource;
        public string application;
        public IntPtr module;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateActCtx(ref ActCtx context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ActivateActCtx(IntPtr context, out IntPtr cookie);
}
