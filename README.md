# SR Desktop

SR Desktop — независимая программа для Windows x64, которая упрощает работу с приложением «СмартРезерв» (Smart Reserve). Она позволяет переключаться между профилями ресторанов на одном компьютере и получать уведомления о новых бронированиях.

**SR Desktop — неофициальный пользовательский проект.** Он не входит в состав сервисов «СмартРезерв» и «Яндекс Еда» и не является продуктом Яндекса или команды «СмартРезерва».

## Статус

Установка и обновление СмартРезерва проходят через RuStore. С версии 0.1.0 оболочка [проверяет обновления через GitHub Releases](UPDATES.md) и после подтверждения устанавливает их при выходе.

Прототип для испытаний. Полный сценарий установки на чистой Windows ещё не подтверждён. Архивы, APK, профили, журналы и готовые EXE в репозиторий не входят.

## Сборка на подготовленном стенде

Исходники и тесты находятся в `PortablePrototype/lab`. Для сборки нужны Windows x64, Python 3.12, компилятор .NET Framework 4.x и локальные файлы, которые не входят в Git. Чистого клона для сборки пока недостаточно.

- `PortablePrototype/lab/SmartReserve.png` — проверяемый по SHA-256 ресурс заставки.
- `PortablePrototype/build/winapk-081` — инструменты, включая JDK 21, LLVM-MinGW, CMake и Ninja.
- `PortablePrototype/build/winapk-110-review` — исходники движка в `source`, подготовленная сборка в `native`, архив `Win.apk-windows-x64.zip` и комплект `SmartReserve-110-Push3` с `trial.sha256`. Хеши входных файлов заданы в скриптах сборки.

Из корня проекта в PowerShell выполните

```powershell
python -B PortablePrototype/lab/build_desktop.py --profiles --feedback
./PortablePrototype/lab/test_desktop.ps1 -Profiles -Feedback
python -B PortablePrototype/lab/test_profiles.py
python -B PortablePrototype/lab/test_feedback.py
```

Результат — `PortablePrototype/build/winapk-110-review/SR-Desktop/SmartReserve.exe`. Закройте предыдущую версию перед запуском. Сборки используют общие профили.

## Движок и лицензии

Используется [Win.apk 1.1.0 от israel2176](https://github.com/israel2176/win.apk/tree/3931202d4fe8e2b2c0b9c7aac307c1d83941ad77). Изменения SR Desktop на 17 декабря 2026 года включают адаптацию запуска, изоляцию профилей, русские диалоги разрешений и обработку уведомлений. Изменения движка находятся в `winapk-110.patch`, `desktop_helper.py`, `permission_ru.py` и `push110_java.py`.

Лицензия движка — [GNU AGPLv3](COPYING). См. также [уведомления о сторонних компонентах](THIRD_PARTY_NOTICES.txt). Перед распространением двоичных сборок необходимо проверить права на комплект поставки и подготовить соответствующие исходники.
