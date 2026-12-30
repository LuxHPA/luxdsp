# LuxDSP

The server of [Lux High Precision Audio](https://luxhpa.github.io). It receives music from Lyrion Music Server (LMS),
Roon, Navidrome, Jellyfin or Plex, processes it with sox_ng2 on the CPU or on a Vulkan GPU, and streams it bit-perfect
to LuxPlayer and LuxDroid. You configure it in its web interface.

For downloads and the user guide, see [luxhpa.github.io](https://luxhpa.github.io). To run `luxdsp`, see its manual
page, [docs/luxdsp.8](docs/luxdsp.8) ([PDF](docs/luxdsp.pdf)).

## Build

The projects reference `luxprotocol`, the protocol between LuxDSP and its players, `luxapi`, the types of the HTTP API,
`luxslimproto`, the SlimProto codec, `luxroonbroker`, the client of the Roon Core, and `luxdesign`, the design system of
the interface, by relative path, so clone the six repositories side by side. The build requires the .NET 10 SDK
and a C compiler, for the Lua library of `luxroonbroker`: `cc`, or on Windows `cl` in a developer shell of Visual
Studio.

```sh
for repo in luxdsp luxprotocol luxapi luxslimproto luxroonbroker luxdesign; do git clone https://github.com/LuxHPA/$repo.git; done
dotnet build luxdsp/LuxDsp.slnx -c Release
dotnet test luxdsp/LuxDsp.slnx
```

To run the server, you need a `sox_ng2` executable next to `luxdsp` or at the path set in `LUXDSP_SOX_PATH`. The
black-box tests that run against a live server are in [tests/blackbox](tests/blackbox/README.md).
`luxdesign/packaging/manual.sh luxdsp luxdsp.8` renders the manual page as a PDF. It requires groff and Ghostscript.

## License

GPL-3.0-or-later, see [LICENSE](LICENSE). The interface includes the Geist fonts (SIL Open Font License 1.1) and the
Lucide icons (ISC License) from `luxdesign`. The release archives include these licenses in `doc/licenses`.
