# vpn-cborchik — pc edition

VPN для Windows: WARP / WireGuard / AmneziaWG (DPI-маскировка), один exe, движок в комплекте.

- язык интерфейса: русский
- движок: `amneziawg.exe` (AmneziaWG 3.1.0, x64) + `wintun.dll`
- профили: WARP (свой ключ, генерация нового), импорт `.conf` WireGuard/AmneziaWG
- статистика: пинг, входящая/исходящая скорость, счётчики
- лог в файл: `%APPDATA%\vpn-cborchik\app.log`
- автозапуск в трее, автоподключение
- автообновление с GitHub
- повышение прав без UAC: при первом запуске создаётся задача планировщика, дальше тихо

## сборка

```
powershell -ExecutionPolicy Bypass -File build.ps1
```

результат: `dist\vpn-cborchik.exe` + `dist\engine\`

## установка

Распаковать архив в любую папку, запустить `vpn-cborchik.exe`. Первый запуск — один UAC,
дальше приложение само поднимает себя через планировщик и запросов не показывает.

автор: vpn-ot-cvetika
