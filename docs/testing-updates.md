# Testing an update

To test an update without publishing, build two versions that look for updates on this computer (bash, Git Bash on
Windows; on macOS use `osx-arm64` for both the runtime and the channel, `packaging/icon.icns` and the single-file options; on Windows `win-x64`,
channel `win`, `TechLogManager.exe` and `src/TechLogManager/Assets/icon.ico`; on Linux `mksquashfs` is needed):

```shell
export DOTNET_ROLL_FORWARD=Major
dotnet tool install vpk --version 1.2.161 --tool-path /tmp/tlmtest/vpk
for v in 3.0.0 3.1.0; do
  dotnet publish src/TechLogManager -c Release -r linux-x64 --self-contained -p:Version=$v \
    -p:UpdateSource=http://localhost:8391/ -o /tmp/tlmtest/app-$v
  /tmp/tlmtest/vpk/vpk pack --packId TechLogManager --packTitle "TechLogManager" --packVersion $v \
    --packDir /tmp/tlmtest/app-$v --mainExe TechLogManager --icon packaging/icon.png \
    --runtime linux-x64 --channel linux --delta None --outputDir /tmp/tlmtest/$v
done
python3 -m http.server 8391 --bind 127.0.0.1 --directory /tmp/tlmtest/3.1.0   # then install and start 3.0.0
```

The downloaded updates are cached (`/var/tmp/velopack` on Linux, `~/Library/Caches/velopack` on macOS, `packages` in the
installation folder on Windows): delete them to start a test again, or the old version updates itself when it starts.
