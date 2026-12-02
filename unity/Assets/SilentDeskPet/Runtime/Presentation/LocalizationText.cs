using System;
using System.Collections.Generic;

namespace SilentDeskPet.Presentation
{
    // Columns follow Localization.AvailableCodes. Keep every locale explicit and offline.
    internal static class LocalizationText
    {
        internal static readonly IReadOnlyList<string> Keys;
        internal static readonly Dictionary<string, int> Index = new Dictionary<string, int>(StringComparer.Ordinal);
        internal static readonly string[][] Values;

        static LocalizationText()
        {
            var keys = new List<string>();
            Values = new string[13][];
            for (int language = 0; language < Values.Length; language++) Values[language] = new string[Rows.Length];
            for (int row = 0; row < Rows.Length; row++)
            {
                if (Rows[row].Length != 14) throw new InvalidOperationException("Incomplete language row: " + Rows[row][0]);
                Index.Add(Rows[row][0], row); keys.Add(Rows[row][0]);
                for (int language = 0; language < Values.Length; language++)
                {
                    string text = Rows[row][language + 1];
                    if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Empty translation: " + Rows[row][0]);
                    Values[language][row] = text;
                }
            }
            Keys = keys.AsReadOnly();
        }

        private static readonly string[][] Rows =
        {
            new[] { "app.name", "Silent desktop pet", "Silent デスクトップペット", "Питомец Silent", "Mascota Silent", "Silent 桌宠", "Silent-Desktopbegleiter", "Compagnon Silent", "Silent жұмыс үстелі кейіпкері", "Silent 데스크톱 펫", "Pupil Silent", "Silent masaüstü dostu", "Улюбленець Silent", "Silent 桌寵" },
            new[] { "tabs.general", "General", "一般", "Общие", "General", "常规", "Allgemein", "Général", "Жалпы", "일반", "Ogólne", "Genel", "Загальні", "一般" },
            new[] { "tabs.actions", "Actions", "動作", "Действия", "Acciones", "动作", "Aktionen", "Actions", "Әрекеттер", "동작", "Akcje", "Hareketler", "Дії", "動作" },
            new[] { "common.preview", "Preview", "プレビュー", "Просмотр", "Vista previa", "预览", "Vorschau", "Aperçu", "Алдын ала көру", "미리 보기", "Podgląd", "Önizle", "Перегляд", "預覽" },
            new[] { "common.stop", "Stop", "停止", "Остановить", "Detener", "停止", "Stoppen", "Arrêter", "Тоқтату", "정지", "Zatrzymaj", "Durdur", "Зупинити", "停止" },
            new[] { "common.restart", "Restart", "再起動", "Перезапустить", "Reiniciar", "重启", "Neustart", "Redémarrer", "Қайта іске қосу", "다시 시작", "Uruchom ponownie", "Yeniden başlat", "Перезапустити", "重新啟動" },
            new[] { "common.all", "All", "すべて", "Все", "Todas", "全部", "Alle", "Tout", "Барлығы", "전체", "Wszystkie", "Tümü", "Усі", "全部" },
            new[] { "settings.cloneLimit", "Maximum characters (including the main one)", "最大数（メインを含む）", "Максимум персонажей, включая основного", "Máximo de personajes, incluido el principal", "角色总数上限（包含主角色）", "Höchstzahl einschließlich Hauptfigur", "Nombre maximal, personnage principal compris", "Негізгі кейіпкерді қоса алғандағы шек", "최대 캐릭터 수(메인 포함)", "Limit postaci, łącznie z główną", "Ana karakter dahil en fazla karakter", "Ліміт персонажів, включно з головним", "角色總數上限（包含主角色）" },
            new[] { "settings.size", "Character size", "キャラクターサイズ", "Размер персонажа", "Tamaño del personaje", "角色大小", "Figurengröße", "Taille du personnage", "Кейіпкер өлшемі", "캐릭터 크기", "Rozmiar postaci", "Karakter boyutu", "Розмір персонажа", "角色大小" },
            new[] { "settings.frameRate", "Frame rate", "フレームレート", "Частота кадров", "Fotogramas por segundo", "动画帧率", "Bildrate", "Fréquence d'images", "Кадр жиілігі", "프레임 속도", "Liczba klatek", "Kare hızı", "Частота кадрів", "動畫幀率" },
            new[] { "settings.fixedPosition", "Lock position", "位置を固定", "Закрепить позицию", "Fijar posición", "固定位置", "Position fixieren", "Fixer la position", "Орынды бекіту", "위치 고정", "Zablokuj pozycję", "Konumu sabitle", "Закріпити позицію", "固定位置" },
            new[] { "settings.keyboard", "React to typing", "タイピングに反応", "Реагировать на набор текста", "Reaccionar al escribir", "响应打字", "Auf Tippen reagieren", "Réagir à la frappe", "Теруге жауап беру", "타이핑에 반응", "Reaguj na pisanie", "Yazmaya tepki ver", "Реагувати на друкування", "回應打字" },
            new[] { "settings.audio", "React to system sound", "システム音に反応", "Реагировать на системный звук", "Reaccionar al sonido del sistema", "响应系统声音", "Auf Systemton reagieren", "Réagir au son du système", "Жүйе дыбысына жауап беру", "시스템 소리에 반응", "Reaguj na dźwięk systemowy", "Sistem sesine tepki ver", "Реагувати на системний звук", "回應系統聲音" },
            new[] { "settings.startup", "Start with Windows", "Windowsと同時に起動", "Запускать с Windows", "Iniciar con Windows", "登录 Windows 时启动", "Mit Windows starten", "Démarrer avec Windows", "Windows-пен бірге іске қосу", "Windows 시작 시 실행", "Uruchamiaj z systemem Windows", "Windows ile başlat", "Запускати з Windows", "登入 Windows 時啟動" },
            new[] { "settings.language", "Language", "言語", "Язык", "Idioma", "界面语言", "Sprache", "Langue", "Тіл", "언어", "Język", "Dil", "Мова", "介面語言" },
            new[] { "actions.search", "Search actions", "動作を検索", "Поиск действий", "Buscar acciones", "搜索动作", "Aktionen suchen", "Rechercher des actions", "Әрекеттерді іздеу", "동작 검색", "Szukaj akcji", "Hareket ara", "Пошук дій", "搜尋動作" },
            new[] { "actions.disableAll", "Disable all actions", "すべての動作を無効にする", "Отключить все действия", "Desactivar todas las acciones", "禁用全部动作", "Alle Aktionen deaktivieren", "Désactiver toutes les actions", "Барлық әрекеттерді өшіру", "모든 동작 끄기", "Wyłącz wszystkie akcje", "Tüm hareketleri kapat", "Вимкнути всі дії", "停用全部動作" },
            new[] { "actions.empty", "No matching actions.", "該当する動作はありません。", "Подходящих действий нет.", "No hay acciones coincidentes.", "没有匹配的动作。", "Keine passenden Aktionen.", "Aucune action correspondante.", "Сәйкес әрекет жоқ.", "일치하는 동작이 없습니다.", "Brak pasujących akcji.", "Eşleşen hareket yok.", "Відповідних дій немає.", "沒有符合的動作。" },
            new[] { "actions.restore", "Enable all actions", "すべての動作を有効にする", "Включить все действия", "Activar todas las acciones", "启用全部动作", "Alle Aktionen aktivieren", "Activer toutes les actions", "Барлық әрекеттерді қосу", "모든 동작 켜기", "Włącz wszystkie akcje", "Tüm hareketleri aç", "Увімкнути всі дії", "啟用全部動作" },
            new[] { "actions.count", "{0} of {1} actions enabled", "{1}件中{0}件が有効", "Включено действий: {0} из {1}", "{0} de {1} acciones activadas", "已启用 {0}／{1} 个动作", "{0} von {1} Aktionen aktiv", "{0} actions activées sur {1}", "{1} әрекеттің {0} қосулы", "{1}개 중 {0}개 동작 사용", "Włączono {0} z {1} akcji", "{1} hareketten {0} tanesi açık", "Увімкнено {0} із {1} дій", "已啟用 {0}／{1} 個動作" },
            new[] { "category.idle", "Idle", "待機", "Ожидание", "Reposo", "待机", "Ruhe", "Repos", "Күту", "대기", "Bezczynność", "Bekleme", "Очікування", "待機" },
            new[] { "category.intro", "Arrival", "登場", "Появление", "Llegada", "登场", "Ankunft", "Arrivée", "Пайда болу", "등장", "Pojawienie", "Geliş", "Поява", "登場" },
            new[] { "category.drag", "Dragging", "ドラッグ", "Перетаскивание", "Arrastre", "拖动", "Ziehen", "Déplacement", "Сүйреу", "드래그", "Przeciąganie", "Sürükleme", "Перетягування", "拖曳" },
            new[] { "category.dance", "Dancing", "ダンス", "Танцы", "Baile", "舞蹈", "Tanz", "Danse", "Би", "춤", "Taniec", "Dans", "Танці", "舞蹈" },
            new[] { "category.touch", "Touch reactions", "タッチ反応", "Реакции на касание", "Reacciones al tocar", "触摸互动", "Berührungsreaktionen", "Réactions au toucher", "Түртуге жауап", "터치 반응", "Reakcje na dotyk", "Dokunma tepkileri", "Реакції на дотик", "觸摸互動" },
            new[] { "category.sit", "Sit / lie", "座る・横になる", "Сидеть / лежать", "Sentarse / tumbarse", "坐躺", "Sitzen / Liegen", "Assis / allongé", "Отыру / жату", "앉기 / 눕기", "Siedzenie / leżenie", "Oturma / uzanma", "Сидіння / лежання", "坐躺" },
            new[] { "category.sleep", "Sleeping", "睡眠", "Сон", "Sueño", "睡眠", "Schlaf", "Sommeil", "Ұйқы", "수면", "Sen", "Uyku", "Сон", "睡眠" },
            new[] { "category.walk", "Walking", "歩く", "Ходьба", "Caminar", "行走", "Gehen", "Marche", "Жүру", "걷기", "Chodzenie", "Yürüme", "Ходьба", "行走" },
            new[] { "category.face", "Expressions", "表情", "Выражения", "Expresiones", "表情", "Mimik", "Expressions", "Бет әлпеті", "표정", "Mimika", "İfadeler", "Вирази обличчя", "表情" },
            new[] { "category.edge", "Screen edges", "画面の端", "Края экрана", "Bordes de pantalla", "屏幕边缘", "Bildschirmränder", "Bords de l'écran", "Экран шеттері", "화면 가장자리", "Krawędzie ekranu", "Ekran kenarları", "Краї екрана", "螢幕邊緣" },
            new[] { "tray.recall", "Recall copies", "分身を戻す", "Убрать копии", "Recoger copias", "收回分身", "Kopien zurückrufen", "Rappeler les copies", "Көшірмелерді қайтару", "분신 회수", "Przywołaj kopie", "Kopyaları geri çağır", "Прибрати копії", "收回分身" },
            new[] { "tray.settings", "Settings", "設定", "Настройки", "Ajustes", "设置", "Einstellungen", "Paramètres", "Баптаулар", "설정", "Ustawienia", "Ayarlar", "Налаштування", "設定" },
            new[] { "tray.exit", "Exit", "終了", "Выход", "Salir", "退出", "Beenden", "Quitter", "Шығу", "종료", "Zakończ", "Çıkış", "Вийти", "結束" },
            new[] { "tray.tip", "Silent desktop pet", "Silent デスクトップペット", "Питомец Silent", "Mascota Silent", "Silent 桌宠", "Silent-Desktopbegleiter", "Compagnon Silent", "Silent жұмыс үстелі кейіпкері", "Silent 데스크톱 펫", "Pupil Silent", "Silent masaüstü dostu", "Улюбленець Silent", "Silent 桌寵" },
            new[] { "error.save", "Could not save: {0}", "保存できませんでした：{0}", "Не удалось сохранить: {0}", "No se pudo guardar: {0}", "保存失败：{0}", "Speichern fehlgeschlagen: {0}", "Enregistrement impossible : {0}", "Сақтау мүмкін болмады: {0}", "저장하지 못했습니다: {0}", "Nie udało się zapisać: {0}", "Kaydedilemedi: {0}", "Не вдалося зберегти: {0}", "儲存失敗：{0}" },
            new[] { "error.start", "Could not start: {0}", "起動できませんでした：{0}", "Не удалось запустить: {0}", "No se pudo iniciar: {0}", "启动失败：{0}", "Start fehlgeschlagen: {0}", "Démarrage impossible : {0}", "Іске қосу мүмкін болмады: {0}", "시작하지 못했습니다: {0}", "Nie udało się uruchomić: {0}", "Başlatılamadı: {0}", "Не вдалося запустити: {0}", "啟動失敗：{0}" },
            new[] { "launcher.extract", "Some program files are missing. Extract the entire ZIP, then open the launcher.", "プログラムファイルが不足しています。ZIP全体を展開してから起動してください。", "Отсутствуют файлы программы. Полностью распакуйте ZIP и запустите программу снова.", "Faltan archivos. Extrae todo el ZIP y abre el iniciador.", "程序文件不完整。请先将压缩包完整解压，再打开启动器。", "Programmdateien fehlen. ZIP vollständig entpacken und dann starten.", "Des fichiers manquent. Extrayez tout le ZIP, puis ouvrez le lanceur.", "Бағдарлама файлдары жетіспейді. ZIP мұрағатын толық шығарып, іске қосқышты ашыңыз.", "프로그램 파일이 없습니다. ZIP 전체를 압축 해제한 후 실행하세요.", "Brakuje plików programu. Rozpakuj cały ZIP i uruchom program.", "Program dosyaları eksik. ZIP dosyasının tamamını çıkarıp başlatıcıyı açın.", "Бракує файлів програми. Повністю розпакуйте ZIP і відкрийте запускник.", "程式檔案不完整。請先將壓縮檔完整解壓縮，再開啟啟動器。" },
            new[] { "launcher.os", "This program requires 64-bit Windows.", "64ビット版Windowsが必要です。", "Требуется 64-разрядная Windows.", "Se requiere Windows de 64 bits.", "桌宠需要 64 位 Windows 系统。", "64-Bit-Windows ist erforderlich.", "Windows 64 bits est requis.", "64 биттік Windows қажет.", "64비트 Windows가 필요합니다.", "Wymagany jest 64-bitowy Windows.", "64 bit Windows gereklidir.", "Потрібна 64-розрядна Windows.", "桌寵需要 64 位元 Windows 系統。" },
            new[] { "launcher.running", "The desktop pet is already running.", "デスクトップペットはすでに起動しています。", "Питомец уже запущен.", "La mascota ya está en ejecución.", "桌宠已经打开了。", "Der Desktopbegleiter läuft bereits.", "Le compagnon est déjà ouvert.", "Кейіпкер іске қосылған.", "펫이 이미 실행 중입니다.", "Pupil jest już uruchomiony.", "Masaüstü dostu zaten çalışıyor.", "Улюбленець уже працює.", "桌寵已經開啟了。" },
            new[] { "launcher.failed", "Windows could not start the desktop pet.", "Windowsがペットを起動できませんでした。", "Windows не смогла запустить питомца.", "Windows no pudo iniciar la mascota.", "Windows 没能启动桌宠。", "Windows konnte den Begleiter nicht starten.", "Windows n'a pas pu démarrer le compagnon.", "Windows кейіпкерді іске қоса алмады.", "Windows에서 펫을 시작하지 못했습니다.", "Windows nie mógł uruchomić pupila.", "Windows masaüstü dostunu başlatamadı.", "Windows не вдалося запустити улюбленця.", "Windows 無法啟動桌寵。" },
            new[] { "launcher.exitCode", "The desktop pet stopped with code {0}.", "ペットがコード{0}で終了しました。", "Питомец завершился с кодом {0}.", "La mascota se cerró con el código {0}.", "桌宠异常退出，退出码为 {0}。", "Der Begleiter wurde mit Code {0} beendet.", "Le compagnon s'est arrêté avec le code {0}.", "Кейіпкер {0} кодымен тоқтады.", "펫이 코드 {0}으로 종료되었습니다.", "Pupil zakończył działanie z kodem {0}.", "Masaüstü dostu {0} koduyla durdu.", "Улюбленець завершився з кодом {0}.", "桌寵異常結束，結束代碼為 {0}。" },
            new[] { "launcher.log", "Log file: {0}", "ログ：{0}", "Журнал: {0}", "Registro: {0}", "日志位置：{0}", "Protokoll: {0}", "Journal : {0}", "Журнал: {0}", "로그 파일: {0}", "Dziennik: {0}", "Günlük: {0}", "Журнал: {0}", "記錄檔位置：{0}" },
            new[] { "launcher.readOnly", "This folder is not writable. Extract the program to a folder where you can save files.", "このフォルダーには書き込めません。保存できる場所へ展開してください。", "Нет прав на запись. Распакуйте программу в доступную для записи папку.", "No se puede escribir en esta carpeta. Extrae el programa en una carpeta con permisos.", "这个文件夹无法写入设置。请将程序完整解压到可以保存文件的文件夹。", "Ordner ist nicht beschreibbar. Programm in einen beschreibbaren Ordner entpacken.", "Ce dossier n'est pas accessible en écriture. Extrayez le programme dans un dossier accessible.", "Бұл қалтаға жазу мүмкін емес. Бағдарламаны файл сақтауға болатын қалтаға шығарыңыз.", "이 폴더에 쓸 수 없습니다. 파일을 저장할 수 있는 폴더에 압축 해제하세요.", "Brak prawa zapisu do folderu. Rozpakuj program do zapisywalnego folderu.", "Bu klasöre yazılamıyor. Programı dosya kaydedebileceğiniz bir klasöre çıkarın.", "Немає права запису до теки. Розпакуйте програму до доступної для запису теки.", "這個資料夾無法寫入設定。請將程式完整解壓縮到可以儲存檔案的資料夾。" },
        };
    }
}
