# Third-party notices

The minimal read-only UDP framing, checksum, memory-read request and response
layout in `custom_components/takt/epsnet.py` are adapted from
[ocervinka/ha-epsnet](https://github.com/ocervinka/ha-epsnet), specifically
`custom_components/epsnet/epsnet_udp.py` at commit
`3d871f71db4fdf47a1e5455ae1528a43c1ad0061`.
The upstream client is not vendored. This integration adds its own targeted
light writes and omits management, discovery and project-storage services.

MIT License

Copyright (c) 2026 Ondrej Cervinka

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
