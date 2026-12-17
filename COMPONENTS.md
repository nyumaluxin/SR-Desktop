# Компоненты SR Desktop

## Движок и изменения

Используется [Win.apk 1.1.0 от israel2176](https://github.com/israel2176/win.apk/tree/3931202d4fe8e2b2c0b9c7aac307c1d83941ad77). Изменения SR Desktop на 17 декабря 2026 года включают адаптацию запуска, изоляцию профилей, русские диалоги разрешений и обработку уведомлений. Изменения движка находятся в [`winapk-110.patch`](PortablePrototype/lab/winapk-110.patch), [`desktop_helper.py`](PortablePrototype/lab/desktop_helper.py), [`permission_ru.py`](PortablePrototype/lab/permission_ru.py) и [`push110_java.py`](PortablePrototype/lab/push110_java.py).

Лицензия движка — [GNU AGPLv3](COPYING). См. также [уведомления о сторонних компонентах](THIRD_PARTY_NOTICES.txt). Перед распространением двоичных сборок необходимо проверить права на комплект поставки и подготовить соответствующие исходники.
