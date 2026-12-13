# LuxDSP

The server of [LuxHPA](https://luxhpa.github.io). It receives the tracks of Lyrion Music Server
(LMS) or Roon, converts and filters them with sox_ng2 on the CPU or on a Vulkan device, and sends
them, bit-perfect, to LuxPlayer and LuxDroid. Its web interface configures it.

To download, install and use LuxHPA, see [luxhpa.github.io](https://luxhpa.github.io). How to run
`luxdsp` is in its manual page, [docs/luxdsp.8](docs/luxdsp.8) ([PDF](docs/luxdsp.pdf)).

## Build

The projects reference `luxprotocol`, the protocol between LuxDSP and its players, `luxapi`, the
types of the HTTP API, `luxslimproto`, the SlimProto codec, and `luxroonbroker`, the client of the
Roon Core, by relative path, so the five repositories are cloned side by side. The build needs the
.NET 10 SDK.

```sh
for repo in luxdsp luxprotocol luxapi luxslimproto luxroonbroker; do git clone https://github.com/LuxHPA/$repo.git; done
dotnet build luxdsp/LuxDsp.slnx -c Release
dotnet test luxdsp/LuxDsp.slnx
```

Running the server needs a `sox_ng2` executable, next to `luxdsp` or named by `LUXDSP_SOX_PATH`.
The black-box tests of the running server are in [tests/blackbox](tests/blackbox/README.md).
`docs/build.sh` renders the manual page into the PDF; it needs groff and Ghostscript.

## License

GPL-3.0-or-later, see [LICENSE](LICENSE). `LuxDsp.Ui/wwwroot/lib/imask/imask.min.js` is IMask,
MIT License, text in `LuxDsp.Ui/wwwroot/lib/imask/LICENSE`.
