# Сборка SR Desktop

## Быстрая проверка после клонирования

Для проверки выбора установленного пакета, изоляции переменных окружения и обработки длинных путей нужны Windows и Python 3.12. Команду выполняйте из корня репозитория.

```powershell
python -B PortablePrototype/lab/test_winapk_host_trial.py
```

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
