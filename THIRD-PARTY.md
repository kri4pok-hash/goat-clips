# Чужие материалы

Тексты лицензий лежат в папке [licenses](licenses).

| Что | Для чего | Лицензия | Источник |
|---|---|---|---|
| FFmpeg 9.1 | звук AAC, NVENC, файлы MP4, просмотр | [LGPL 3](licenses/FFmpeg-LGPL-3.0.txt), дополняет [GPL 3](licenses/GPL-3.0.txt) | [ffmpeg.org](https://ffmpeg.org) |
| FFmpeg.AutoGen 9.0.1.1 | вызов FFmpeg из C# | [MIT](licenses/FFmpeg.AutoGen.txt) | [GitHub](https://github.com/Ruslan-B/FFmpeg.AutoGen) |
| Vortice.Windows 3.9.0 | захват экрана, Direct3D | [MIT](licenses/Vortice.txt) | [GitHub](https://github.com/amerkoleci/Vortice.Windows) |
| Vortice.Mathematics | часть Vortice | [MIT](licenses/Vortice.Mathematics.txt) | [GitHub](https://github.com/amerkoleci/Vortice.Mathematics) |
| SharpGen.Runtime | часть Vortice | [MIT](licenses/SharpGen.txt) | [GitHub](https://github.com/SharpGenTools/SharpGenTools) |
| NAudio 2.2.1 | захват звука | [MIT](licenses/NAudio.txt) | [GitHub](https://github.com/naudio/NAudio) |
| Microsoft WebView2 1.0.4443.33 | заставка | [BSD](licenses/WebView2.txt) | [NuGet](https://www.nuget.org/packages/Microsoft.Web.WebView2) |
| .NET 10, WPF, Windows Forms | среда программы | [лицензия](licenses/dotnet.txt), [состав](licenses/dotnet-third-party.txt) | [GitHub](https://github.com/dotnet/core) |
| C#/WinRT | часть .NET для Windows | [MIT](licenses/CsWinRT.txt) | [GitHub](https://github.com/microsoft/CsWinRT) |
| Шрифт Anton | надпись на заставке | [OFL 1.1](licenses/Anton-OFL.txt) | [GitHub](https://github.com/googlefonts/AntonFont) |

Иконка, заставка и рисунок козла сделаны для приложений GOAT.

## FFmpeg

В готовой программе лежат неизменённые библиотеки `avcodec`, `avformat`, `avutil`, `swresample` и `swscale` из сборки [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds/releases/tag/autobuild-2026-12-31-12-43), вариант `win64-lgpl-shared`. Частей под GPL (x264, x265) в ней нет.

- Исходники FFmpeg: [коммит 8012bd6348](https://github.com/FFmpeg/FFmpeg/tree/8012bd6348d71fba31006a7eb94d8d9c3b877be2). Их архив приложен к каждому выпуску.
- Скрипты сборки и версии остальных библиотек внутри неё: [коммит f965778](https://github.com/BtbN/FFmpeg-Builds/tree/f9657781b2b015692f7de1cbb54cb5a8301eb323).

Это отдельные файлы в папке `ffmpeg`. Их можно заменить своей совместимой сборкой FFmpeg 9 с теми же именами файлов.

[Параметры сборки FFmpeg](licenses/FFmpeg-build.txt). Библиотеки допускают замену и отладку изменений в них, включая обратную разработку для этой цели.
