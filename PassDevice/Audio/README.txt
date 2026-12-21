Sounds: beep, alarm1, alarm2, alarm3, alarmfull  (.wav, .ogg or .mp3)

Easiest: do NOT rebuild. Put them next to the DLL in a folder called Assets:
  BepInEx/plugins/PassDevice/PassDevice.dll
  BepInEx/plugins/PassDevice/Assets/beep.wav  (etc.)
The plugin also accepts an "Audio" folder there, or sounds embedded in the DLL (put them in this folder and rebuild).
Make the alarm loops seamless: they repeat until the stage changes.
