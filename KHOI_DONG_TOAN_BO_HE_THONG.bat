@echo off
title Smart Parking - Khoi Dong Toan Bo He Thong (All-in-One)
color 0A

:: Kiem tra quyen Administrator
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo [THONG BAO] Dang tu dong yeu cau quyen Administrator...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process cmd -ArgumentList '/c \"\"%~f0\"\"' -Verb RunAs"
    exit /b
)

echo ====================================================================
echo    SMART PARKING - KHOI DONG TOAN BO HE THONG (ALL-IN-ONE)
echo    1. Tu dong Fix Firewall & Mang Private cho ESP32 + Dien thoai
echo    2. Khoi dong Backend (.NET 9 + MQTT 1883 + Web/WS 5000)
echo    3. Kiem tra cong ket noi 1883 / 5000 & In dia chi IPv4
echo    4. Tu dong bat Ngrok (mo Web qua 4G / WiFi ngoai)
echo    5. Tu dong mo Giao dien Web (http://127.0.0.1:5000)
echo ====================================================================
echo.

:: 1. Tat cac tien trinh cu neu dang chay (tranh xung dot cong / khoa file)
echo [1/6] Dang don tien trinh cu (Backend & Ngrok)...
taskkill /f /im backend_net.exe >nul 2>&1
taskkill /f /im dotnet.exe >nul 2>&1
taskkill /f /im ngrok.exe >nul 2>&1
timeout /t 1 /nobreak >nul

:: 2. Tu dong chuyen mang sang Private & mo Tuong lua cho ESP32 + Dien thoai
echo [2/6] Dang cau hinh Mang Private & Mo Tuong lua (Port 1883 & 5000)...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-NetConnectionProfile | Set-NetConnectionProfile -NetworkCategory Private" >nul 2>&1
netsh advfirewall firewall delete rule name="SmartParking_MQTT" >nul 2>&1
netsh advfirewall firewall delete rule name="SmartParking_HTTP" >nul 2>&1
netsh advfirewall firewall delete rule name="SmartParking_Dotnet" >nul 2>&1
netsh advfirewall firewall delete rule name="SmartParking_Backend" >nul 2>&1
netsh advfirewall firewall delete rule name="dotnet" dir=in action=block >nul 2>&1

netsh advfirewall firewall add rule name="SmartParking_MQTT" dir=in action=allow protocol=TCP localport=1883 profile=any enable=yes >nul 2>&1
netsh advfirewall firewall add rule name="SmartParking_HTTP" dir=in action=allow protocol=TCP localport=5000 profile=any enable=yes >nul 2>&1
netsh advfirewall firewall add rule name="SmartParking_Dotnet" dir=in action=allow program="%ProgramFiles%\dotnet\dotnet.exe" enable=yes profile=any >nul 2>&1
netsh advfirewall firewall add rule name="SmartParking_Backend" dir=in action=allow program="%~dp0backend_net\bin\Release\net9.0\backend_net.exe" enable=yes profile=any >nul 2>&1
echo       =^> Da mo Firewall thanh cong!

:: 3. Bien dich Backend moi nhat
echo [3/6] Dang bien dich ma nguon Backend moi nhat...
cd /d "%~dp0backend_net"
dotnet build -c Release
if %errorlevel% neq 0 (
    echo [LOI] Bien dich Backend that bai! Vui long kiem tra lai code.
    cd /d "%~dp0"
    pause
    exit /b
)
cd /d "%~dp0"

:: 4. Khoi dong Backend trong cua so rieng
echo [4/6] Dang khoi dong Backend Standalone (HTTP 5000 & MQTT 1883)...
start "Smart Parking Backend (HTTP 5000 & MQTT 1883)" /D "%~dp0backend_net" cmd /k "dotnet run -c Release --no-build"

:: Doi Backend mo cong san sang
timeout /t 3 /nobreak >nul

:: 5. Khoi dong Ngrok tu xa (neu da cai ngrok)
echo [5/6] Dang kiem tra va bat Ngrok truy cap tu xa (4G / WiFi khac)...
where ngrok >nul 2>&1
if %errorlevel% equ 0 (
    start "Smart Parking Ngrok (4G / Remote)" cmd /k "ngrok http 5000"
    timeout /t 3 /nobreak >nul
) else (
    echo       [BO QUA] Chua tim thay ngrok.exe trong he thong.
)

:: 6. Tu dong mo Giao dien Web qua HTTP (ho tro day du PWA & WebSocket)
echo [6/6] Dang mo Giao dien Web Smart Parking...
start "" "http://127.0.0.1:5000"

echo.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
    "$p1883 = Get-NetTCPConnection -LocalPort 1883 -State Listen -ErrorAction SilentlyContinue;" ^
    "$p5000 = Get-NetTCPConnection -LocalPort 5000 -State Listen -ErrorAction SilentlyContinue;" ^
    "Write-Host '====================================================================' -ForegroundColor Cyan;" ^
    "Write-Host '   TRANG THAI HE THONG SMART PARKING SAU KHI KHOI DONG' -ForegroundColor Cyan;" ^
    "Write-Host '====================================================================' -ForegroundColor Cyan;" ^
    "if ($p1883) { Write-Host '[PORT 1883 - MQTT]:   DANG MO (ESP32 san sang ket noi)' -ForegroundColor Green } else { Write-Host '[PORT 1883 - MQTT]:   CHUA MO' -ForegroundColor Red };" ^
    "if ($p5000) { Write-Host '[PORT 5000 - HTTP]:   DANG MO (Web & WebSocket san sang)' -ForegroundColor Green } else { Write-Host '[PORT 5000 - HTTP]:   CHUA MO' -ForegroundColor Red };" ^
    "Write-Host '';" ^
    "Write-Host 'Dia chi IPv4 may tinh (dung cho ESP32 & WiFi noi bo):' -ForegroundColor Yellow;" ^
    "Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.InterfaceAlias -notlike '*Loopback*' -and $_.IPAddress -notlike '169.254.*' } | ForEach-Object { Write-Host ('  - ' + $_.InterfaceAlias + ': ' + $_.IPAddress + '  =>  http://' + $_.IPAddress + ':5000') -ForegroundColor White };" ^
    "try {" ^
    "    $ng = Invoke-RestMethod -Uri 'http://127.0.0.1:4040/api/tunnels' -TimeoutSec 2 -ErrorAction Stop;" ^
    "    if ($ng.tunnels.Count -gt 0) {" ^
    "        Write-Host '';" ^
    "        Write-Host ('Link Ngrok (4G / WiFi ngoai): ' + $ng.tunnels[0].public_url) -ForegroundColor Cyan;" ^
    "    }" ^
    "} catch {};" ^
    "Write-Host '====================================================================' -ForegroundColor Cyan;"

echo.
echo [HOAN TAT] Hay giu cua so Backend va Ngrok chay ngam khi su dung!
echo.
pause
