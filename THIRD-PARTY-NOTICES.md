# Third-party components / Сторонние компоненты

The application's AGPL-3.0-only license applies to its own code. The dynamically
linked components retain their own licenses. Do not remove their notices.
Exact versions and corresponding upstream source locations:

| Component | Version | License / source |
|---|---|---|
| .NET and Windows Desktop | 10.0.16 | MIT; https://github.com/dotnet/runtime/tree/v10.0.16 and https://github.com/dotnet/winforms/tree/v10.0.16 |
| CefSharp | 158.0.70 | BSD; https://github.com/cefsharp/CefSharp/tree/v158.0.70 |
| Chromium Embedded Framework | 158.0.7+g8900448 | BSD; https://github.com/chromiumembedded/cef/tree/8900448 |
| Chromium | 158.0.8127.108 | BSD-style and third-party licenses; https://chromium.googlesource.com/chromium/src/+/refs/tags/158.0.8127.108 |
| LibVLCSharp + WinForms | 3.10.2 | LGPL-2.1-or-later; https://code.videolan.org/videolan/LibVLCSharp |
| VideoLAN.LibVLC.Windows | 3.0.24 | NuGet package declares LGPL-2.1-or-later; VLC modules may have individual licenses; https://download.videolan.org/pub/videolan/vlc/3.0.24/ and https://code.videolan.org/videolan/vlc |
| Microsoft VC++ Redistributable | official x64 v14 (from https://aka.ms/vc14/vc_redist.x64.exe) | proprietary Microsoft redistributable terms; https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist |

The native VLC and CEF libraries are unmodified and replaceable. Original
package metadata: https://www.nuget.org/packages/CefSharp.WinForms.NETCore/158.0.70 ,
https://www.nuget.org/packages/VideoLAN.LibVLC.Windows/3.0.24 ,
https://www.nuget.org/packages/LibVLCSharp.WinForms/3.10.2 .
Full LGPL/GPL texts and available runtime package license notices are in
licenses/. CEF's distribution README documents the upstream Chromium notices.
Before public redistribution, review the exact third-party binary licenses and
make corresponding sources available as required (including VLC plugins and
Chromium third-party components).
