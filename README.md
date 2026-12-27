# EZCAP 401P Helper (Korean UI)

An **unofficial** control app for the ezcap 401P capture card, which Windows lists as `ezcap GameDock Extreme Pro`. It is not affiliated with ezcap.

The app does what you would normally open the vendor's UVC Multi-Tool for (signal info, audio levels, LED style, HDCP and EDID), with a Korean interface. It also adds one thing the vendor tool can't do: status LEDs that turn themselves off.

> The app's interface is in Korean. This README is in English so more people can find it.

## Why this exists

- **The vendor tool's LED menu does nothing on the 401P.** UVC Multi-Tool V3.6.9 sends its LED commands to I2C address `0x0D`, but the 401P's LED controller sits on **bus 3 at `0x3A`**.
- Parts of the vendor tool are in Chinese.
- The status LEDs stay lit all the time, whether the card is waiting for HDMI or capturing. I wanted them to light up when something changes and then go dark.

## Features

| Tab | What it does |
|---|---|
| 영상 정보 (Video info) | Input port, HDMI cable, signal lock, resolution, refresh rate, color format, bit depth, scan type, HDR, input HDCP, audio sample rate |
| 오디오 (Audio) | Mic, line in, line out and HDMI volume. Slide a channel to 0 to mute it. |
| LED | HDMI IN and RUN LED styles for when there is an HDMI signal, the white no-signal blink on or off, and an on-time for each state, plus **auto-off**: the LEDs light up only when the HDMI state changes, then go dark once that state's on-time runs out |
| 장치 · EDID (Device · EDID) | Device name, serial and firmware version; HDCP on/off; EDID presets (default, 1080p at 120/144/165/240 Hz, 1440p at 120/144 Hz); a button that opens the vendor tool |
| 프로그램 (App) | Close to tray, start with Windows, automatic updates |

- Runs in the system tray. Closing the window hides it to the tray.
- Can start with Windows, straight to the tray (a checkbox on the 프로그램 tab). Turn this on if you want the LEDs to stay dark after a reboot.
- **Updates itself** from this repository's releases. You can turn this off; see [Updates](#updates).
- **No firmware updater.** A bad flash can brick the card, so firmware updates stay with the vendor tool. The "open vendor tool" button releases the device, launches UVC Multi-Tool, and reconnects once you close it.

## Getting started

1. **Get the app.** Download `ezcap401p.exe` from [Releases](https://github.com/s0ma02/Ezcap401p_LED_control_forKorean/releases/latest), or [build it yourself](#building).
2. **Get the vendor firmware package** for the 401P. It contains `UVC Multi-Tool-V3.6.9-….exe`.
3. **Run `ezcap401p.exe`.** On first launch it asks you to pick that UVC Multi-Tool exe. It copies the two SDK DLLs that are packed inside it (`RTICE_SDK_x86.dll` and `RTK_IO_x86.dll`) into the app's folder. This happens once.
   - If you put the vendor exe in a `vendor` folder next to `ezcap401p.exe`, the app finds it without asking.
   - The DLLs belong to the vendor, so they are not in this repository.

```
ezcap401p\
├─ ezcap401p.exe
├─ RTICE_SDK_x86.dll     ← created on first launch
├─ RTK_IO_x86.dll        ← created on first launch
└─ vendor\
   └─ UVC Multi-Tool-V3.6.9-20261123.exe   (optional)
```

The release exe isn't code-signed, so Windows SmartScreen may warn you the first time you run it. If you'd rather not run a prebuilt binary, building from source takes a few seconds.

## Usage

- **Open the window:** double-click the tray icon, or run `ezcap401p.exe` again.
- **Quit:** right-click the tray icon and choose 종료 (Exit), or run `ezcap401p.exe --exit`.
- **LED auto-off works only while the app is running.** If you quit with auto-off on, the LEDs stay off only until the card resets: after a PC restart it turns them back on. Let the app start with Windows so it can turn them off again. With auto-off unchecked, the LEDs stay on in the style for the current HDMI state.
- **Out of the box:** with no HDMI signal the LED blinks white for 2 minutes and then goes dark; when a signal arrives it shows blue breathing for 5 seconds. "No signal" also covers a plugged-in cable whose source is off or not sending a picture.
- **Which style you see depends on what the card is doing:** white blink with no signal, the HDMI IN style (factory: blue breathing) with a signal, and the RUN style (factory: rainbow) while an app such as OBS is receiving video. The app lights the LED only when the HDMI state changes, so opening OBS later doesn't light it. That is on purpose: the goal is a light that doesn't stay on.
- **With no signal, the card always blinks white**, whatever HDMI IN and RUN styles are set. So for that state you can only turn the blink on or off.
- Changing a setting previews it only when it belongs to the current HDMI state.
- **Don't run the vendor tool at the same time.** If both programs talk to the card at once, their replies can get mixed up. Open the vendor tool with the button on the Device · EDID tab instead.
- Settings are saved to `settings.ini` and a log to `ezcap401p.log`, both next to the exe.

### Updates

The app asks GitHub for the latest release 20 seconds after it starts and every 6 hours after that. When there is a newer version, it:

1. downloads `ezcap401p.exe` from this repository's release and checks its size, SHA-256 and version against the release info,
2. waits until its window is hidden, the LEDs are dark and the vendor tool isn't open,
3. swaps the exe and restarts in the tray. Your settings stay as they are.

If the new version fails to start, the app goes back to the old one and doesn't install that version by itself again. The hash check catches damaged downloads, but the exe isn't code-signed, so updating means trusting this repository.

To turn this off, uncheck "새 버전이 나오면 자동으로 업데이트" on the 프로그램 (App) tab. The app then contacts GitHub only when you press "지금 업데이트 확인" (Check for updates now). Versions before 1.2.0 have no updater, so download 1.2.0 by hand once.

Command-line options:

| Option | Effect |
|---|---|
| `--tray` | Start hidden in the tray |
| `--exit` | Close the running instance |
| `--probe` | Read device values without changing anything and save them to `probe.txt` (for troubleshooting) |

## Tested with

- ezcap 401P, firmware `2422.02.02.01` (`401P_2422_20261109.img`)
- UVC Multi-Tool V3.6.9 (2026-11-23)
- Windows 11

Checked on real hardware: video info (matches the vendor tool), all four volume controls, LED styles and auto-off, handing the device to the vendor tool and reconnecting afterwards, and DLL extraction.

**Not tested yet: the HDCP toggle and EDID switching.** They call the same SDK functions the same way the vendor tool does, but nobody has flipped them on a real card yet. Before switching EDID, the app re-checks the preset's header and checksum.

## Technical notes

Everything below comes from studying how UVC Multi-Tool V3.6.9 calls the vendor SDK.

**LED controller** (I2C bus 3, 7-bit address `0x3A`)

| Register | Meaning | Values |
|---|---|---|
| `0x01` | LED enable | 1 on (factory), 0 off. Not in the vendor tool; found by testing. |
| `0x03` | HDMI IN style, shown with a signal while no app is receiving video | 0 off, 1 green breathing, 2 blue breathing (factory: 2) |
| `0x04` | RUN style, shown while an app is receiving video | 0 off, 1 flowing, 2 rainbow, 3 blue breathing, 4 green breathing, 5 blue blinking, 6 green blinking (factory: 2) |
| `0x30` | Controller ID | 1 or 2 (2 on the card I tested) |

- With no HDMI signal and `0x01` = 1, the controller blinks white no matter what `0x03` and `0x04` hold (checked with RUN 0, 2 and 5). Setting `0x01` to 0 stops the blink, and with `0x01` = 0 nothing lights up even if RUN is set to a style.
- The app writes `0x01` = 1 whenever it lights the LEDs and `0x01` = 0 when it turns them off. How `0x01` = 0 behaves while a signal is present hasn't been checked on its own.
- `0x02` also reads 1; its purpose is unknown and the app doesn't touch it.

- Read: `AT_System_Get_ExternalMCU_cmd(3, 0x3A, 1, {reg}, 1, out)`
- Write: `AT_System_Send_ExternalMCU_cmd(3, 0x3A, 5, {reg, value, 0, 0, 0})`
- `0x03` and `0x04` keep their values after a power cycle. `0x01` doesn't: it read 1 again after the PC was shut down and restarted.

**Audio** (slider value `v` → SDK call; 0 means muted)

| Channel | Range | SDK call |
|---|---|---|
| Mic | 0–47 | mixer bit 0 + `AT_Audio_Set_ADC_VolumeGain(v - 17)` |
| Line in | 0–31 | mixer bit 1 + I2C bus 0, address `0x1B`, register `0x0F` ← `31 - v` (same value for both channels) |
| Line out | 0–62 | `AT_Audio_Set_DACHP_Mute` + `AT_Audio_Set_HPOUTgain(v - 50)` |
| HDMI | 0–103 | mixer bit 2 + `AT_Audio_Set_HdmiDPRX_VolumeGain(v - 73)` |

The mixer is `AT_Audio_Get/Set_UacOut2_MixerSource`.

**EDID:** the card stores several presets in flash. `AT_EDID_Flash_Get_Default_table` and `AT_EDID_Flash_Set_Default_table(index)` read and pick the active one: 0 default, 1 1080p120, 2 1440p120, 3 1080p144, 4 1440p144, 5 1080p165, 6 1080p240.

## Building

- Windows with .NET Framework 4.x, which ships with Windows 10 and 11. The build uses its C# compiler (`%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe`), so there is nothing to install.
- Run `build.bat`. It builds for x86 because the SDK DLLs are 32-bit.

## License

[MIT](LICENSE) © 2026 s0ma02

The license covers the code in this repository only. The vendor's SDK DLLs and UVC Multi-Tool are not included and not covered by it.

## Disclaimer

This is an unofficial tool; use it at your own risk. "ezcap" is a trademark of its owner.
