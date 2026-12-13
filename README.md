# Ally Flow

**[Скачать установщик Windows x64](https://github.com/ppmarkek/XboxAllyX/releases/download/v0.1.0-beta.2/AllyFlow-Setup-x64.exe)**  
Запустите установщик и откройте Ally Flow через меню «Пуск» или ярлык на рабочем столе.
Распаковка и отдельная установка .NET не нужны. Сборка без цифровой подписи.
Если антивирус сообщает об угрозе, не отключайте защиту. Сохраните название обнаружения и путь к файлу.

Приложение для ROG Xbox Ally X (RC73XA), которое помогает один раз подобрать режим генерации кадров для каждой игры и дальше запускать её с геймпада без повторной настройки. Подробный план — в [PLAN.md](PLAN.md).

Что умеет первая версия:

- управляет AMD Fluid Motion Frames (AFMF) через AMD ADLX: читает состояние, перед изменением записывает исходное значение на диск, после игры возвращает его, только если вы сами не меняли настройку;
- хранит профили игр отдельно для батареи и сети (`%LOCALAPPDATA%\AllyFlow\profiles.json`);
- сравнивает режимы: замер исходного FPS и времени кадра через PresentMon, оценка шлейфов и отклика по шкале 0–3, сохранение победителя. Если замер недоступен, режим можно оценить вручную;
- восстанавливает настройку после сбоя приложения при следующем запуске;
- управляется геймпадом, есть быстрое отключение AFMF сочетанием кнопок или клавиш.

Ally Flow не внедряет DLL в игры, не меняет файлы игр и не устанавливает драйверы. Настройка AFMF в драйвере AMD глобальная: она действует на все игры.

## Состав

| Папка | Что внутри |
|---|---|
| `native\` | `AllyFlow.Native.dll` (C API над ADLX) и консольная диагностика `allyflow-diag.exe`, C++ |
| `src\AllyFlow.Core` | Контракты, контроллер AFMF, профили, журнал сессий и восстановление |
| `src\AllyFlow.Metrics` | Замер кадров через PresentMon, датчики GPU и батареи, экспорт CSV/JSON |
| `src\AllyFlow.App` | Интерфейс на WinUI 3 |
| `tests\` | Тесты xUnit для Core и Metrics |
| `docs\` | Протоколы испытаний на устройстве и шаблоны отчётов |

## Что нужно для сборки

- Windows 10 19041 или новее, x64.
- .NET SDK 10 (версия закреплена в `global.json`). Подойдёт установка в `%USERPROFILE%\.dotnet`: `build.ps1` найдёт её сам.
- Visual Studio с компонентом «Разработка классических приложений на C++» (x64 toolset, CMake и Ninja входят в состав) и Windows SDK. Нужен только для `native\`.
- git (скрипт `native\fetch-adlx.ps1` скачивает AMD ADLX SDK по закреплённому тегу).
- Интернет при первой сборке: ADLX SDK, PresentMon 2.6.1 (проверяется SHA256) и пакеты NuGet.

## Сборка

Всё сразу, Release x64, с тестами:

```powershell
.\build.ps1
```

Ключи: `-SkipNative`, `-SkipPresentMon`, `-SkipTests`, `-VsPath <путь к Visual Studio>`.

По шагам:

```powershell
.\native\build.ps1                                  # native\out\bin\AllyFlow.Native.dll и allyflow-diag.exe
.\src\AllyFlow.Metrics\tools\fetch-presentmon.ps1   # src\AllyFlow.Metrics\tools\presentmon\PresentMon-2.6.1-x64.exe
dotnet build AllyFlow.slnx -c Release
dotnet test AllyFlow.slnx -c Release
```

Сборка приложения копирует `AllyFlow.Native.dll`, `allyflow-diag.exe` и PresentMon в папку приложения. Если DLL или PresentMon нет, сборка выдаёт предупреждение `AF0001` или `AF0002` и всё равно завершается. Приложение тогда покажет ADLX как недоступный или предложит ручную оценку вместо замера.

## Запуск

```powershell
.\src\AllyFlow.App\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\AllyFlow.App.exe
```

Приложение распакованное (без MSIX), Windows App SDK лежит рядом с exe, поэтому папку можно скопировать на устройство целиком. Одновременно работает только один экземпляр.

- Замер кадров требует запуска от имени администратора или членства в группе «Пользователи журналов производительности» (Performance Log Users): `net localgroup "Performance Log Users" %USERNAME% /add`, затем выйти из системы и войти снова. Без этих прав на вкладке «Сравнение» будет указана причина, а режим можно оценить вручную и сохранить.
- Режим разработки с тестовыми службами (драйвер AMD не используется, замеры имитируются, профили не сохраняются): задайте `ALLYFLOW_DEV_SERVICES=1` перед запуском. В окне появится баннер. С `ALLYFLOW_DEV_NO_ADLX=1` заглушка имитирует машину без ADLX.
- `ALLYFLOW_PRESENTMON=<путь к exe>` указывает другой PresentMon.

Данные приложения лежат в `%LOCALAPPDATA%\AllyFlow`: `profiles.json`, `session-journal.json` (существует только во время сессии), `ui-journal.log`, `runs\` (экспорт замеров).

## Диагностика на ROG Xbox Ally X

1. Скопируйте на устройство папку приложения (или только `allyflow-diag.exe` и `AllyFlow.Native.dll` из `native\out\bin`).
2. Откройте PowerShell в этой папке и выполните отчёт только для чтения:

   ```powershell
   .\allyflow-diag.exe --json report.json
   ```

3. Проверка переключения AFMF **меняет реальную настройку драйвера**, затем возвращает её. Закройте игры и Ally Flow (приложение и диагностика используют общий замок `Local\AllyFlow.AfmfWriter` и не меняют AFMF одновременно):

   ```powershell
   .\allyflow-diag.exe --toggle-test --json toggle.json
   ```

4. Приложите `report.json` и `toggle.json` к отчёту по шаблону [docs/templates/device-report.md](docs/templates/device-report.md).

Поля отчёта и коды выхода описаны в [native/README.md](native/README.md).

## Документация

- [docs/01-manual-afmf-test.md](docs/01-manual-afmf-test.md) — ручной тест AFMF до работы с приложением.
- [docs/02-device-test-matrix.md](docs/02-device-test-matrix.md) — матрица испытаний и шкала шлейфов.
- [docs/03-stage-gates.md](docs/03-stage-gates.md) — критерии готовности этапов.
- [docs/templates/](docs/templates/) — шаблоны отчёта и журнала прогонов.
