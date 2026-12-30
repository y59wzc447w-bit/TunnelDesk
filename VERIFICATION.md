# Результаты проверки

- .NET SDK 8.0.428, конфигурация Release, win-x64.
- `dotnet build TunnelDesk.sln -c Release`: успешно, 0 предупреждений, 0 ошибок.
- xUnit: **66 пройдено, 0 ошибок, 0 пропусков**.
- Официальный sing-box 1.12.14 принимает сгенерированные конфиги VLESS Reality, VLESS WS, VLESS gRPC, Trojan, Hysteria2 и WireGuard через `sing-box check`.
- DPAPI round-trip, зашифрованная резервная копия, отказ при повреждении хранилища проверены на Windows.
- Self-contained UI и single-file updater опубликованы для win-x64; WPF-окно успешно запущено и осмотрено.
- SHA-256 официального архива sing-box совпал с digest релиза. `wintun.dll` имеет статус Authenticode `Valid`, издатель WireGuard LLC.

Проверка не создавала TUN и не меняла действующие маршруты компьютера. Реальный обмен через VPN, аварийная очистка драйвера, logoff и Windows 10 требуют отдельной приёмки с рабочим сервером и правами администратора. План приёмки находится в README.

Self-update использует `https://api.github.com/repos/y59wzc447w-bit/TunnelDesk/releases/latest` с `User-Agent: TunnelDesk-Client`. Тесты проверяют JSON релиза, SemVer, asset/checksum selection, SHA-256, отказ при tampering, unsigned-режим, ZIP traversal/дубликаты. Интеграционные тесты запускают реальный Windows PowerShell и проверяют сохранение конфигурации/DPAPI и откат при заблокированном файле.

Authenticode опционален; сертификат издателя не задан. Основной CI выпускает ZIP и SHA256SUMS, подписанный setup.exe не выпускался. Полный переход между двумя установленными версиями с живым VPN требует отдельной приёмки.
