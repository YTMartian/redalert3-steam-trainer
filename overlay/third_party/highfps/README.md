# High FPS for Steam RA3 1.12 and Uprising 1.0

Adapted from Richard Jin’s RA3-HighFPS-1.12 v1.1.1, based on lemiqx’s RA3 High FPS. See [NOTICE.txt](NOTICE.txt) and [LICENSE](LICENSE). The generator and its generated code are GPL v3. This version ports the addresses to Steam 1.12 and Uprising 1.0, shares the overlay pause gate, uses a 67/67/66 ms tick schedule and moves switching and restoration to the overlay. No installer, on-disk game edits or LAA changes are included.

Normal builds use the checked-in tables `overlay/src/highfps_data.inc` and `overlay/src/highfps_ep1.inc`. To regenerate from the repository root using unmodified local Steam images, run in PowerShell after creating the overlay build directory.

```powershell
& "$env:WINDIR/Microsoft.NET/Framework/v4.0.30319/csc.exe" /nologo /optimize /out:overlay\build\FpsGen.exe overlay\third_party\highfps\Steam112.cs overlay\third_party\highfps\Generate.cs
& ./overlay/build/FpsGen.exe ./ra3_1.12.game ./overlay/src/highfps_data.inc
```

For Uprising, set `$ep1Image` to the path of Steam's `Data\ra3ep1_1.0.game` and run the following commands.

```powershell
& "$env:WINDIR/Microsoft.NET/Framework/v4.0.30319/csc.exe" /nologo /define:UPRISING /optimize /out:overlay\build\FpsEp1Gen.exe overlay\third_party\highfps\Steam112.cs overlay\third_party\highfps\Generate.cs
& ./overlay/build/FpsEp1Gen.exe $ep1Image ./overlay/src/highfps_ep1.inc
```

The generator checks 107 input sites per version and verifies relocation at a third base. The runtime checks the shared frame gate separately from the other 106 sites. Code and writable clocks occupy separate pages. The independent zoom option replaces only the manual height clamp and two far-plane references. Render interpolation, W3D and scheduling share one timestamp per frame. The two timing modes preserve the current effect clock when switching.

For the offline test, run `overlay\tools\tests\test_highfps.bat` from a Visual Studio x86 Native Tools prompt after a Release build. The test uses a synthetic engine, timer and client in a separate process for each version. It checks tick counts, effect cadence, pause, frame-by-frame motion, W3D timing and independent zoom, collision rejection and restoration. It does not test GPU output or load the game.
