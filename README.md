# TunnelDesk

Windows 10 1809+ / Windows 11 x64, WPF / .NET 8, sing-box 1.12.14 и официальный Wintun 0.14.1. Системный TUN `tun0`, VLESS TLS/Reality, Hysteria2, Trojan, WireGuard, DNS через DoH, split tunneling, DPAPI и обновления напрямую из GitHub Releases.

Репозиторий: [y59wzc447w-bit/TunnelDesk](https://github.com/y59wzc447w-bit/TunnelDesk). Сборки: [Releases](https://github.com/y59wzc447w-bit/TunnelDesk/releases). Для подключения нужен ваш работающий VPN-ключ или URL подписки; VPN-сервер не входит в проект.

## Запуск

1. Скачайте `TunnelDesk-win-x64.zip` и `SHA256SUMS.txt` из одного релиза.
2. Проверьте хеш командой `Get-FileHash ./TunnelDesk-win-x64.zip -Algorithm SHA256`, сравните со строкой архива в `SHA256SUMS.txt`.
3. Распакуйте архив в отдельную папку. Запустите `TunnelDesk.exe`, подтвердите UAC. .NET Runtime устанавливать не нужно.
4. Добавьте ключ или HTTPS-подписку, выберите сервер и подключитесь. Сворачивание скрывает окно в трей; закрытие окна отключает туннель и завершает приложение.

Весь комплект должен оставаться вместе: `TunnelDesk.exe`, DLL/runtime, `TunnelDesk.Updater.exe`, `Apply-Update.ps1`, `release-settings.json`, каталог `core` с `sing-box.exe` и `wintun.dll`. Распаковывайте новые версии целиком, если обновляете вручную. Сборки без Authenticode могут показывать предупреждение Windows.

## Сборка и тесты

Установите .NET SDK 8 x64 и Git. В PowerShell из корня проекта:

```powershell
./scripts/Fetch-Dependencies.ps1
dotnet build ./TunnelDesk.sln -c Release
./scripts/Test.ps1
./scripts/Publish.ps1 -Version 1.0.1 -GitHubRepository y59wzc447w-bit/TunnelDesk
./scripts/Package.ps1
```

`Fetch-Dependencies.ps1` загружает закреплённые официальные архивы sing-box/Wintun, проверяет их SHA-256 и подпись Wintun. Драйвер и ядро не хранятся в git. `Test.ps1` задаёт путь к ядру для интеграционных `sing-box check` тестов. Тесты не создают TUN и не изменяют действующие маршруты. `Publish.ps1` публикует self-contained win-x64 UI и single-file updater; принимает также `-Dotnet C:/path/to/dotnet.exe`, `-Destination`, `-FrameworkDependent`.

`Package.ps1` создаёт в `dist/`:

- `TunnelDesk-win-x64.zip` — готовый клиент с зависимостями и лицензиями;
- `TunnelDesk-source.zip` — исходники без `.git`, `bin`, `obj`, результатов тестов и выходных архивов;
- `SHA256SUMS.txt` — SHA-256 обоих архивов в формате `hash  filename`.

При `-FrameworkDependent` потребуется Desktop Runtime 8; официальные CI-сборки всегда self-contained. Для разработки UI запускается из повышенного терминала. Одновременно разрешён один экземпляр, поскольку `tun0` общий для машины.

## Создание репозитория и первый push

В этом проекте локальный git уже инициализирован. Для нового форка/собственной копии:

1. Создайте пустой **публичный** репозиторий на GitHub без автоматически созданного README. Публичные Releases скачиваются без токена; приватные репозитории текущий updater не поддерживает.
2. Укажите ваш `OWNER/REPO` в `src/TunnelDesk.UI/release-settings.json`:

```json
{
  "gitHubRepository": "OWNER/REPO",
  "publisherThumbprints": [],
  "publisherCertificateSha256": [],
  "ruleSets": []
}
```

3. Выполните из корня проекта (пропустите `git init`/первый commit, если уже есть):

```powershell
git init -b main
git add .
git commit -m "Initial TunnelDesk client with GitHub Releases updates"
git remote add origin https://github.com/OWNER/REPO.git
git push -u origin main
```

Если `origin` уже настроен, используйте `git remote set-url origin https://github.com/OWNER/REPO.git`. В `.gitignore` исключены результаты сборки, временные архивы, локальные секреты, сертификаты и DPAPI-данные; перед первым push просмотрите `git diff --cached --stat`.

## Первый релиз и CI/CD

Workflow `.github/workflows/release.yml` запускается при push тега `v*` либо вручную через Actions → Release Windows x64 → Run workflow (поле `tag`, например `v1.0.2`). Стабильный тег должен быть строго `vMAJOR.MINOR.PATCH`.

```powershell
git tag v1.0.1
git push origin v1.0.1
```

На `windows-latest` workflow:

1. Устанавливает .NET 8 SDK и загружает закреплённые зависимости.
2. Выполняет `dotnet build` и все xUnit/интеграционные тесты через `dotnet test`.
3. Публикует self-contained win-x64; версия сборки берётся из тега. В опубликованный `release-settings.json` записывается **текущий** `${{ github.repository }}`, чтобы форк обновлялся из собственного репозитория.
4. Создаёт ZIP, исходники и SHA256SUMS, сохраняет build/test artifacts.
5. Создаёт стабильный GitHub Release с автоматически сформированными release notes и прикладывает три файла.

Используется встроенный `GITHUB_TOKEN` с `contents: write` только у release-job; личный PAT и сертификат не нужны. Организационная политика GitHub должна разрешать Actions и создание Releases. При ручном запуске существующий тег должен указывать на выбранный ref; отсутствующий тег создаётся GitHub на коммите сборки. Существующий релиз не перезаписывается: для исправления выпустите новый тег.

Первую ZIP-сборку пользователи устанавливают вручную. Для следующей версии измените код, обновите `<Version>` в `Directory.Build.props` для локальных сборок, выполните тесты, закоммитьте и отправьте следующий тег. CI сам передаст версию тега в `dotnet publish`, поэтому клиент с `1.0.1` обнаружит `v1.0.2`. Теги должны быть монотонно возрастающими. Не публикуйте старые теги как latest.

## Как работает self-update

При запуске и каждые 24 часа клиент делает HTTPS-запрос к:

```text
https://api.github.com/repos/OWNER/REPO/releases/latest
User-Agent: TunnelDesk-Client
Accept: application/vnd.github+json
X-GitHub-Api-Version: 2022-11-28
```

`https://github.com/OWNER/REPO/releases/latest` — адрес страницы для человека, а не REST API. Клиент нормализует `tag_name` (`v1.0.2` → `1.0.2`) и сравнивает SemVer с версией запущенной сборки. Draft/prerelease и откат версии не устанавливаются. GitHub API может вернуть 404 до первого релиза или 403/429 при ограничениях; клиент продолжит работу и повторит проверку позднее. Токен в приложение не встраивается.

Из `assets` выбирается `TunnelDesk-win-x64.zip`; при отсутствии ZIP допускается один `TunnelDesk-win-x64.exe`, `TunnelDesk-win-x64-setup.exe` или `TunnelDesk-1.0.2-win-x64-setup.exe` (EXE должен быть совместим с Inno Setup silent-параметрами). Контрольная сумма берётся из `<asset_name>.sha256` при наличии, иначе `SHA256SUMS.txt` того же релиза. Имена файлов сверяются точно, неоднозначные записи отклоняются. Поддерживаются GNU-строки `hash  filename`, `hash *filename`; отдельный `.sha256` может содержать только 64 hex-символа.

**SHA-256 обязателен**, как и HTTPS на всех редиректах. Метаданные asset должны указывать на `github.com/OWNER/REPO/releases/download/<тот же tag>/...`. Отсутствующая, неправильная или дублирующаяся сумма блокирует обновление. Пакет ограничен 512 MiB; после загрузки показывается баннер «Обновить и перезапустить». Release body выводится как обычный текст.

**Authenticode опционален.** Пустые `publisherThumbprints` и `publisherCertificateSha256` разрешают неподписанную сборку при обязательной корректной SHA-256. Если заданы отпечатки, требуется Windows Authenticode `Valid` и совпадение SHA-1 thumbprint (40 hex) либо SHA-256 сертификата (64 hex). Для ZIP проверяется `TunnelDesk.exe` после безопасной распаковки; для EXE — сам установщик. `publisherCertificateSha256` сохранён для совместимости со старой конфигурацией. Хеш из того же релиза защищает целостность загрузки, но не защищает от захвата аккаунта/репозитория: включите 2FA GitHub и ограничьте права публикации. Настраивайте сертификат, если нужна независимая проверка издателя.

При нажатии обновления клиент останавливает `tun0` и sing-box, создаёт защищённый ACL каталог `%TEMP%/TunnelDesk-update-<GUID>`, копирует туда независимый helper и `Apply-Update.ps1`. Внешний скрипт ждёт завершения точного PID/времени старта клиента, helper повторно сверяет SHA-256 при блокировке пакета от записи, распаковывает ZIP в TEMP и проверяет необязательную подпись. Далее скрипт:

- отклоняет выход за каталог, ZIP symlink, повторяющиеся пути, слишком большой архив и reparse points в путях установки;
- сохраняет резервные копии всех заменяемых файлов, затем накладывает новую версию поверх папки приложения;
- сохраняет `release-settings.json`, DPAPI-файлы и legacy portable-каталоги `data`/`userdata`;
- при ошибке копирования пытается восстановить все заменённые файлы из backup;
- запускает `TunnelDesk.exe` после успешной установки.

Настройки, ключи и подписки находятся в `%LOCALAPPDATA%/TunnelDesk` и вообще не затрагиваются ZIP-установкой. При ошибке подробности расположения backup без ключей записываются в `%LOCALAPPDATA%/TunnelDesk/update-error.txt`; временные данные остаются для восстановления. При блокировке файлов другим процессом или выключении питания автоматическое восстановление может потребовать ручного вмешательства. Прежние файлы runtime не удаляются: обновление поддерживает наложение текущего формата пакета, а миграции/удаление устаревших компонентов — задача будущего установщика.

`release-settings.json` уже установленного клиента можно отредактировать рядом с EXE при закрытом приложении; после запуска используется новый `gitHubRepository`. ZIP updater сохраняет этот локальный выбор. Для отключения проверок задайте `gitHubRepository: null`.

## VPN, ключи и маршрутизация

TUN создаётся с `interface_name: tun0`, `address: ["172.19.0.1/30", "fdfe:dcba:9876::1/126"]`, MTU 1400, `auto_route: true`, `strict_route: true`, `stack: system`. Поле `inet4_address` удалено в sing-box 1.12 и заменено официальным `address`. WireGuard используется через современный endpoint. Перед запуском выполняется `sing-box check`. Драйвер Wintun поставляется в `core/wintun.dll`.

DNS TCP/UDP 53 и распознанный DNS проходят через `hijack-dns` и DoH `https://1.1.1.1/dns-query` с `detour: proxy`. IPv4 и IPv6 направлены в TUN; `strict_route` ограничивает Windows multihomed DNS. IP сервера и локальные подсети идут напрямую; в настройках можно исключить полные пути `.exe` и домены `.ru`/`.рф`. Доменные правила зависят от распознавания домена и DNS-кэша приложений.

Примеры URI (адреса и ключи замените своими):

```text
vless://UUID@vpn.example.com:443?security=reality&sni=www.example.com&pbk=BASE64URL_PUBLIC_KEY&sid=abcd&fp=chrome&type=tcp&flow=xtls-rprx-vision#Location
hy2://PASSWORD@vpn.example.com:443?sni=vpn.example.com#Location
trojan://PASSWORD@vpn.example.com:443?sni=vpn.example.com#Location
wg://PRIVATE_KEY@vpn.example.com:51820?publickey=PUBLIC_KEY&address=10.8.0.2%2F32,fd00%3A%3A2%2F128#Location
```

WireGuard URI не стандартизован: здесь используются private key в userinfo, query `publickey`, `address` (CIDR через запятую), опционально `presharedkey`, `reserved=1,2,3`. Кодируйте ключи через URL encoding; `+` сохраняется. TLS verification не отключается: `insecure=1`/`allowInsecure=1` отклоняются. VLESS поддерживает TCP, WS, gRPC, HTTPUpgrade; Hysteria2 — Salamander.

Подписка — UTF-8 строки URI или base64/base64url такого списка, до 4 MiB / 2000 серверов. Clash YAML и произвольный sing-box JSON не импортируются. Фоновое обновление подписок при запуске и каждые 6 часов атомарно сохраняет список через DPAPI CurrentUser; при ошибке остаются прежние данные. Резервная копия `settings.dpapi.bak` тоже зашифрована. ACL каталога допускает текущего пользователя, SYSTEM и администраторов. Runtime JSON с ключом удаляется при штатном выходе и следующем запуске.

В UI отображаются состояние, таймер, трей, скорости и приблизительные объёмы трафика из Clash API, URL-test. Clash API доступен только на случайном loopback-порту с секретом на каждую сессию. Ядро находится в Job Object `KILL_ON_JOB_CLOSE`; штатно получает Ctrl+C, затем при тайм-ауте завершается принудительно. Очистка остаточного адаптера через SetupAPI использует GUID-журнал и не затрагивает чужие интерфейсы.

## SRS и подписки

Обновления подписок и SRS остаются отдельными от GitHub self-update. Для SRS добавьте в `release-settings.json`:

```json
"ruleSets": [
  { "tag": "direct-sites", "manifestUrl": "https://example.com/rules/direct-sites.json" }
]
```

Манифест SRS содержит `download_url` и `sha256`; образец — `examples/rules-manifest.json`. Клиент обновляет его при запуске и каждые 24 часа, проверяет размер до 32 MiB, SHA-256, `sing-box rule-set decompile` и атомарно заменяет базу. Наборы являются direct-исключениями; используйте доверенный источник. Обновлённые правила и список серверов применяются при следующем подключении, текущий туннель не перезапускается.

## Ограничения и приёмка

Постоянный kill switch не реализован: при отключении VPN обычное соединение восстанавливается. Имя самого VPN-сервера разрешается системным DNS перед установкой маршрутов; используйте IP + SNI, если нежелателен bootstrap DNS. Нельзя гарантировать исполнение cleanup при сбое питания/ОС: следующий повышенный запуск повторяет восстановление по `owned-adapter.json`. Другие VPN и драйверы фильтрации могут конфликтовать со strict routing.

Перед публичным использованием проверьте реальный VPN на Windows 10/11: IPv4/IPv6/DNS/UDP, локальные подсети, исключения, disconnect/logoff/аварийное завершение и отсутствие остаточного `tun0`. Self-update проверьте между двумя версиями: корректный ZIP должен сохранять настройки и перезапускать клиент; повреждённый пакет и неверный thumbprint должны блокироваться. Тесты включают GitHub JSON, SemVer, контрольные суммы, unsigned-режим, ZIP traversal и реальную функцию копирования/rollback PowerShell, но не заменяют проверку полного обновления установленного клиента.

## Структура и лицензии

`src/TunnelDesk.UI` — WPF/трей/расписание; `TunnelDesk.Core/KeyParser` — URI; `SingBoxEngine` — JSON/процесс/Clash API; `NetworkGuard` — права/драйвер/очистка; `Security` — DPAPI/ACL/HTTPS; `UpdateManager` — GitHub/SHA-256/ZIP/подписки/SRS; `TunnelDesk.Updater` — независимый helper; `scripts/Apply-Update.ps1` — подмена файлов; `tests` — xUnit; `.github/workflows/release.yml` — CI/CD. `installer/TunnelDesk.iss` — опциональный Inno Setup, основной CI выпускает ZIP.

GPL-3.0-or-later, см. `LICENSE`, `COPYING` и `THIRD-PARTY-NOTICES.md`. Официальные зависимости: [sing-box 1.12.14](https://github.com/SagerNet/sing-box/releases/tag/v1.12.14), [Wintun](https://www.wintun.net/). Описание GitHub API: [Get the latest release](https://docs.github.com/en/rest/releases/releases#get-the-latest-release).

## Sota Connect и импорт конфигураций в 1.0.3

Вставьте ключ с префиксом `acb` и нажмите «Добавить». После удаления пробельных символов требуется от 12 латинских букв, цифр, знаков `_` и `-`. Проверьте домен в диалоге перед отправкой. «Обновить подписку / ключ» использует сохранённый ключ и тот же ID устройства. Оба значения хранятся в settings.dpapi текущего пользователя Windows. Удаление ключа отключает обновление его локаций. Зашифрованная резервная копия может содержать прежние данные.

Адаптер по умолчанию использует стороннее описание v1. GET к `https://lteswag.com/api/v1/public/connection/list` передаёт `X-Access-Key`, `X-HWID` и `X-Device-Name`. При выборе локации используются `connection/connect` с gate_id и необязательным gateway_name, при завершении — `connection/disconnect`. Совместимость с актуальным API v2 на реальном аккаунте не проверена. Для другого контракта передайте в SotaKeyResolver реализацию ISotaApiClient или SotaRestClient с SotaApiOptions. Режим PostJson переносит ключ и идентификатор в JSON под именами KeyField и DeviceField. При смене домена в сборке обновите адрес в диалоге и запросите новое согласие для сохранённых ключей.

Также поддерживаются списки URI, Base64, Shadowsocks SIP002 и legacy, JSON sing-box с отдельными серверами VLESS, Hysteria2, Trojan, Shadowsocks и WireGuard. Сетевые правила и слушатели задаёт TunnelDesk. Цепочки detour, внешние файлы и отключение проверки TLS не поддерживаются.
