@echo off
setlocal
set PPC_BIN=C:\devkitPro\devkitPPC\bin
pushd "%~dp0"

"%PPC_BIN%\powerpc-eabi-as.exe" -mvle -mregnames Kernel-E98.S -o Kernel-E98.o
if errorlevel 1 goto :fail

"%PPC_BIN%\powerpc-eabi-ld.exe" -T Kernel-E98.ld Kernel-E98.o -o Kernel-E98.elf
if errorlevel 1 goto :fail

"%PPC_BIN%\powerpc-eabi-objcopy.exe" -O binary Kernel-E98.elf Kernel-E98.bin
if errorlevel 1 goto :fail

del /Q Kernel-E98.o Kernel-E98.elf 2>nul
echo [OK] Built Kernel-E98.bin successfully.
popd
exit /b 0

:fail
echo [ERROR] Failed to build Kernel-E98.bin.
popd
exit /b 1
