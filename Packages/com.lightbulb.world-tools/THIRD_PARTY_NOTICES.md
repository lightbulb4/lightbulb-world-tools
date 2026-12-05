# Third-Party Notices

## ArchiTech.VideoPlayerShim - resolver repair template

Source: <https://gitlab.com/techanon/videoplayershim>

Included in: `Editor/VideoPlayerShimResolverRepair.cs` (source patterns and repair template)

The source patterns and repair template are based on the affected resolver logic in `Editor/PlayModeUrlResolverShim.cs` from the 1.5.0 through 1.7.0 releases. The repair adds early non-HTTPS passthrough where needed and separates resolver errors from successful URL output. It preserves the existing source header and attribution.

ISC License

Copyright © 2023-2024 by ArchiTechVR

Permission to use, copy, modify, and/or distribute this software for any purpose with or without fee is hereby granted,
provided that the above copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED “AS IS” AND ISC DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS SOFTWARE
INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL ISC BE LIABLE FOR ANY
SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE,
DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

## Bunny83 Utilities - UV Viewer

Source: <https://github.com/Bunny83/Utilities/tree/master/UVViewer>

Included file: `Editor/UVViewer/UVViewer.cs`

The included source is based on upstream Git blob `5ca7654e2de5d45c6524c0bdf30f028af0aa3c07`. Its Unity menu path was changed to place the command under **Tools > Lightbulb**. Line rendering uses temporary editor materials, released on close/reload, instead of generating shader and material assets in Resources.

MIT License

Copyright (c) 2018 Bunny83

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
