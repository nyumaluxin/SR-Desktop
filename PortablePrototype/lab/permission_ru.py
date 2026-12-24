"""Russian UI strings for Win.apk permission helpers. No edits to APKs or permission decisions."""
import json
import re

TEXT = {
    "Do you want to install this app?": "Установить приложение?",
    "Do you want to update this app?": "Обновить приложение?",
    "{0} asks to install it.": "Запрос на установку от {0}.",
    "{0} asks to update it with the copy it has ({1}).": "{0} предлагает обновление ({1}).",
    "{0} asks to install it. It asks for: {1}.": "{0} запрашивает установку. Разрешения: {1}.",
    "{0} asks to install another app right after the last one.": "{0} сразу запрашивает установку ещё одного приложения.",
    "{0} asks to install it. Who signed it could not be checked.": "{0} запрашивает установку. Не удалось проверить издателя.",
    "Install": "Установить",
    "Update": "Обновить",
    "Cancel": "Отмена",
    "Show details": "Подробнее",
    "Hide details": "Скрыть подробности",
    "Installing…": "Устанавливаем…",
    "Getting the app's name and icon…": "Получаем название и значок…",
    "Converting the app's code. This happens once.": "Подготавливаем приложение к первому запуску…",
    "Getting Win.apk ready. This happens once.": "Подготавливаем компоненты к первому запуску…",
    "Allow": "Разрешить",
    "Don't allow": "Не разрешать",
    "Precise location": "Точное местоположение",
    "Allow {0} to find, connect to, and determine the relative position of nearby devices?":
        "Разрешить приложению {0} находить устройства поблизости, определять их расположение и подключаться к ним?",
    "These are the Bluetooth devices near this PC.": "Речь об устройствах Bluetooth рядом с компьютером.",
    "Allow {0} to send you notifications?": "Разрешить приложению {0} отправлять уведомления?",
    "They show as Windows notifications.": "Уведомления будут появляться в Windows.",
    "Allow {0} to access this PC's location?": "Разрешить приложению {0} определять местоположение компьютера?",
    "Allow {0} to access this PC's location all the time?": "Разрешить приложению {0} всегда определять местоположение компьютера, в том числе в фоновом режиме?",
    "Windows' location settings apply too.": "Будут действовать и настройки геолокации Windows.",
    "Allow {0} to take pictures and record video?": "Разрешить приложению {0} делать снимки и записывать видео?",
    "Windows' camera settings apply too.": "Будут действовать и настройки камеры в Windows.",
    "Allow {0} to record audio?": "Разрешить приложению {0} записывать звук?",
    "Windows' microphone settings apply too.": "Будут действовать и настройки микрофона в Windows.",
    "Allow {0} to access your contacts?": "Разрешить приложению {0} доступ к контактам?",
    "Allow {0} to access your calendar?": "Разрешить приложению {0} доступ к календарю?",
    "Allow {0} to make and manage phone calls?": "Разрешить приложению {0} совершать звонки и управлять ими?",
    "Allow {0} to access your phone call logs?": "Разрешить приложению {0} доступ к журналу звонков?",
    "Allow {0} to send and view SMS messages?": "Разрешить приложению {0} отправлять и читать СМС?",
    "This PC has none of these for the app to find.": "На этом компьютере такие данные приложению недоступны.",
    "Allow {0} to access your physical activity?": "Разрешить приложению {0} получать данные о физической активности?",
    "Allow {0} to access sensor data about your vital signs?": "Разрешить приложению {0} получать данные о состоянии здоровья с датчиков?",
    "Allow {0} to access sensor data about your vital signs all the time?": "Разрешить приложению {0} всегда получать данные о состоянии здоровья с датчиков, в том числе в фоновом режиме?",
    "This PC has no such sensors.": "На этом компьютере нет таких датчиков.",
    "Allow {0} to access photos, videos, music, audio, and other files on this PC?": "Разрешить приложению {0} доступ к фото, видео, музыке, аудиозаписям и другим файлам на компьютере?",
    "Allow {0} to access photos, videos, music, and audio on this PC?": "Разрешить приложению {0} доступ к фото, видео, музыке и аудиозаписям на компьютере?",
    "Allow {0} to access music and audio on this PC?": "Разрешить приложению {0} доступ к музыке и аудиозаписям на компьютере?",
    "Allow {0} to access photos and videos on this PC?": "Разрешить приложению {0} доступ к фото и видео на компьютере?",
    "Allow {0} to access photos, media, and files on this PC?": "Разрешить приложению {0} доступ к фотографиям, медиафайлам и другим файлам на компьютере?",
    "Allow {0} to manage all files?": "Разрешить приложению {0} управлять всеми файлами?",
    "It can read, change and delete every file in your Downloads, Pictures, Documents, Music and Videos.":
        "Приложение сможет читать, изменять и удалять любые файлы в папках «Загрузки», «Изображения», «Документы», «Музыка» и «Видео».",
    "Allow {0} to manage media?": "Разрешить приложению {0} управлять медиафайлами?",
    "It can change or delete photos, videos and music that other apps made, without asking you.":
        "Приложение сможет изменять и удалять фото, видео и музыку других приложений без подтверждения.",
    "Allow {0} to display over other apps?": "Разрешить приложению {0} показывать окна поверх других приложений?",
    "On Windows such windows stay inside the app's own window.": "В Windows такие окна остаются внутри окна приложения.",
    "Allow {0} to install other apps?": "Разрешить приложению {0} устанавливать другие приложения?",
    "Win.apk still asks you before each app it installs.": "SR Desktop запросит подтверждение перед каждой установкой.",
}


def localize(code):
    runtime = code[code.index("std::wstring question(const Identity&"):code.index("int special_access_info(")]
    questions = re.findall(r'fmt\(L"(Allow [^"]+)"', runtime)
    notes = re.findall(r'note = L"([^"]+)"', runtime)
    assert len(questions) == 19 and len(notes) == 7, (len(questions), len(notes))
    for key in questions + notes + ["Allow", "Don't allow", "Precise location"]:
        assert key in TEXT and TEXT[key].count("{0}") == key.count("{0}"), key
    def literal(text):
        return "L" + json.dumps(text, ensure_ascii=False)
    table = ",\n".join("        {" + literal(k) + ", " + literal(v) + "}" for k,v in TEXT.items())
    marker = "const wchar_t* tr(const wchar_t* en) {"
    init = "        const int code = permission_main(argc, argv);"
    assert code.count(marker) == code.count(init) == 1
    return code.replace(marker, """static bool sr_permission_ui = false;
const wchar_t* tr(const wchar_t* en) {
    if (sr_permission_ui) {
        static const std::map<std::wstring, const wchar_t*> ru = {
""" + table + """
        };
        const auto it = ru.find(en);
        if (it != ru.end()) return it->second;
    }""").replace(init, "        sr_permission_ui = true;\n" + init)
