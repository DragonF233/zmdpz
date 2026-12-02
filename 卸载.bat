@echo off
setlocal EnableExtensions EnableDelayedExpansion
title 排轴器卸载
chcp 936 >nul 2>&1

rem ============================================================
rem  终末地可视化排轴器 卸载脚本
rem  做的事：杀进程 / 删协议注册表 / 清计划任务残留 / 删运行时文件
rem           / 删日志目录 / 删整个程序目录
rem  只在「这个 bat 和 可视化排轴器.html 或 pz_main.cs 同目录」时才删整个目录。
rem ============================================================

rem ---- 自提权：提示条是管理员进程，杀它和删目录都需要管理员 ----
net session >nul 2>&1
if not "%errorlevel%"=="0" (
    echo 需要管理员权限，正在请求提权……
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs" >nul 2>&1
    exit /b
)

set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
cd /d "%HERE%" 2>nul

cls
echo ================================================================
echo   终末地可视化排轴器  卸载
echo   程序目录：%HERE%
echo ================================================================
echo.
echo 将要执行：
echo   [1] 结束正在运行的 排轴器 / 提示条 进程
echo   [2] 删除 5 个自定义协议注册表项   HKCU\Software\Classes\axis-*
echo   [3] 清理可能残留的计划任务
echo   [4] 删除运行时文件               overlay_pro_*.txt  overlay_rhythm_*.txt
echo   [5] 删除日志目录                 %%LOCALAPPDATA%%\AxisPlanner
echo   [6] 删除整个程序目录             %HERE%
echo.
echo 注意：键位设置和轴库存在浏览器 localStorage 里，不在这个目录。
echo       想留着的话，先在页面「数据备份」里导出一份，重装后再导入。
echo.
set "YN="
set /p "YN=确认卸载请输入 Y 再回车（直接回车 = 取消）："
if /i not "%YN%"=="Y" goto :cancelled

echo.
echo [1/6] 结束进程……
for %%N in ("可视化排轴器.exe" "排轴提示条.exe" "悬浮条.exe" "音游悬浮条.exe" "ult_test.exe") do (
    taskkill /F /T /IM %%~N >nul 2>&1
)
ping -n 3 127.0.0.1 >nul
for %%N in ("可视化排轴器.exe" "排轴提示条.exe" "悬浮条.exe" "音游悬浮条.exe" "ult_test.exe") do (
    taskkill /F /T /IM %%~N >nul 2>&1
)

echo [2/6] 删除协议注册表项……
for %%P in (axis-overlay axis-overlay-pro axis-overlay-super axis-overlay-rhythm axis-author) do (
    reg delete "HKCU\Software\Classes\%%P" /f >nul 2>&1
)

echo [3/6] 清理计划任务残留……
for %%T in (AxisPlanner AxisPlannerStartup AxisPlannerOverlay AxisPlannerOverlayPro EndfieldAxisPlanner) do (
    schtasks /Delete /TN "%%T" /F >nul 2>&1
)

echo [4/6] 删除运行时文件……
del /f /q "%HERE%\overlay_pro_pos.txt" >nul 2>&1
del /f /q "%HERE%\overlay_pro_scale.txt" >nul 2>&1
del /f /q "%HERE%\overlay_pro_port.txt" >nul 2>&1
del /f /q "%HERE%\overlay_rhythm_port.txt" >nul 2>&1
del /f /q "%HERE%\overlay_pro.log" >nul 2>&1
del /f /q "%HERE%\overlay_rhythm.log" >nul 2>&1

echo [5/6] 删除日志目录……
if exist "%LOCALAPPDATA%\AxisPlanner" rd /s /q "%LOCALAPPDATA%\AxisPlanner" >nul 2>&1

echo [6/6] 删除程序目录……
set "ISDIR=0"
if exist "%HERE%\可视化排轴器.html" set "ISDIR=1"
if exist "%HERE%\pz_main.cs" set "ISDIR=1"
if "%ISDIR%"=="0" (
    echo.
    echo   这里看着不像排轴器的安装目录，跳过「删整个目录」这一步。
    echo   请手动删掉：%HERE%
    echo   注册表、进程、运行时文件、日志已经清理完了。
    echo.
    pause
    exit /b 0
)

set "TAIL=%TEMP%\pz_uninstall_tail.bat"
(
    echo @echo off
    echo ping -n 3 127.0.0.1 ^>nul
    echo cd /d "%SystemDrive%\"
    echo rd /s /q "!HERE!"
    echo del /f /q "%%~f0"
) > "%TAIL%"

echo.
echo 已经清理完毕。这个窗口会关掉，程序目录约 2 秒后自动删除。
echo 如果目录还在，等几秒后手动删一下就行，里面只剩空壳也占不到什么空间。
start "" /min cmd /c "%TAIL%"
exit /b 0

:cancelled
echo.
echo 已取消，什么都没动。
echo.
pause
exit /b 0
