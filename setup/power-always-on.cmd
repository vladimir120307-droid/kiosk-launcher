@echo off
rem Optional, run as Administrator: the PC never sleeps or turns the screen off on mains power.
rem (KioskLauncher already keeps the display on while it runs; this also covers the sign-in screen.)
powercfg /change monitor-timeout-ac 0
powercfg /change standby-timeout-ac 0
powercfg /change hibernate-timeout-ac 0
echo Power settings updated.
pause
