@echo off
title WAN Chat 一键启动器
cd /d "%~dp0"

:menu
cls
echo ============================================
echo   WAN Chat 一键启动 (Broker 广域网聊天)
echo ============================================
echo   1. 启动服务器
echo   2. 启动客户端
echo   0. 退出
echo ============================================
set /p act=请选择 (1/2/0): 
if "%act%"=="1" goto server
if "%act%"=="2" goto client
if "%act%"=="0" exit /b
goto menu

:server
cls
echo --- 启动服务器 ---
echo   1. Python
echo   2. C++   (需已编译 cpp\server.exe)
echo   3. Java  (需已编译 java\Server.class)
set /p langs=选择语言 (1/2/3): 
set /p port=监听端口 (默认 9000): 
if "%port%"=="" set "port=9000"
if "%langs%"=="2" goto srv_cpp
if "%langs%"=="3" goto srv_java
goto srv_py

:srv_py
echo 正在启动 Python 服务器，端口 %port% ...
start "WAN Chat Server (Python)" cmd /k "python python\server.py %port%"
goto after_start

:srv_cpp
if not exist "cpp\server.exe" (
  echo 未找到 cpp\server.exe，请先编译 C++ 服务器 (见 README)。
  pause
  goto menu
)
echo 正在启动 C++ 服务器，端口 %port% ...
start "WAN Chat Server (C++)" cmd /k "cpp\server.exe %port%"
goto after_start

:srv_java
if not exist "java\Server.class" (
  echo 未找到 java\Server.class，请先编译 Java 服务器 (见 README)。
  pause
  goto menu
)
echo 正在启动 Java 服务器，端口 %port% ...
start "WAN Chat Server (Java)" cmd /k "java -cp java Server %port%"
goto after_start

:after_start
echo.
echo 服务器已在新窗口启动。可回到本窗口继续启动客户端。
pause
goto menu

:client
cls
echo --- 启动客户端 ---
echo   1. Python
echo   2. C++   (需已编译 cpp\client.exe)
echo   3. Java  (需已编译 java\Client.class)
set /p langc=选择语言 (1/2/3): 
set /p ip=服务器地址 (默认 127.0.0.1): 
if "%ip%"=="" set "ip=127.0.0.1"
set /p portc=服务器端口 (默认 9000): 
if "%portc%"=="" set "portc=9000"
if "%langc%"=="2" goto cli_cpp
if "%langc%"=="3" goto cli_java
goto cli_py

:cli_py
start "WAN Chat Client (Python)" cmd /k "python python\client.py %ip% %portc%"
goto after_client

:cli_cpp
if not exist "cpp\client.exe" (
  echo 未找到 cpp\client.exe，请先编译 C++ 客户端 (见 README)。
  pause
  goto menu
)
start "WAN Chat Client (C++)" cmd /k "cpp\client.exe %ip% %portc%"
goto after_client

:cli_java
if not exist "java\Client.class" (
  echo 未找到 java\Client.class，请先编译 Java 客户端 (见 README)。
  pause
  goto menu
)
start "WAN Chat Client (Java)" cmd /k "java -cp java Client %ip% %portc%"
goto after_client

:after_client
echo.
echo 客户端已在新窗口启动。可再启动多个客户端模拟聊天室多人。
pause
goto menu