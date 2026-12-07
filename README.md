# 📺 CuriousApes-MediathekView-Downloader (Jellyfin Plugin)

> Dies ist ein Community-Fork von [CatNoir2006/jellyfin-plugin-MediathekViewDL](https://github.com/CatNoir2006/jellyfin-plugin-MediathekViewDL) mit zusätzlichen Funktionen, die noch nicht (oder noch nicht als Release) im Original-Plugin verfügbar sind, u. a. Erkennung fehlender Tonspuren, Auflösung der echten Originalversion-Sprache (ARD, arte) und Zusammenführung Sender-übergreifender Tonspur-Varianten (arte, ZDF/ZDFneo/3sat). Installiert wird dieser Fork über ein eigenes Repository (siehe [Installation](#-installation)) und läuft unabhängig vom Original-Plugin.

**Ein leistungsstarkes Jellyfin-Plugin zum Suchen und Herunterladen von Inhalten aus den öffentlich-rechtlichen Mediatheken (ARD, ZDF, etc.).**

Dieses Plugin integriert die [MediathekViewWeb-API](https://mediathekviewweb.de/) direkt in Jellyfin. Es ermöglicht das automatische Abonnieren von Sendungen, das intelligente Verwalten von Downloads und die nahtlose Integration in Ihre Medienbibliothek.

---

## 📑 Inhalt

*   [✨ Features](#-features)
*   [🚀 Installation](#-installation)
*   [🧙 Einrichtungs-Assistent](#-einrichtungs-assistent)
*   [⚙️ Konfiguration & Nutzung](#-konfiguration--nutzung)
    *   [Manuelle Suche](#-manuelle-suche)
    *   [Allgemeine Einstellungen](#-allgemeine-einstellungen)
    *   [Abonnements (Automatische Downloads)](#-abonnements-automatische-downloads)
    *   [Downloads](#-downloads)
    *   [Logs](#-logs)
*   [🧠 Funktionsweise](#-funktionsweise)
*   [❤️ Danksagung & Disclaimer](#-danksagung--disclaimer)

---

## ✨ Features

| Bereich | Funktionen |
| :--- | :--- |
| **🔎 Suche & Abos** | • **Automatische Downloads:** Neue Episoden Ihrer Lieblingssendungen werden sofort geladen.<br>• **Manuelle Suche:** Durchsuchen Sie die gesamte Mediathek direkt in Jellyfin.<br>• **Smart Filters:** Filtern nach Thema, Sender oder Titel. |
| **💾 Download-Manager** | • **Zentrale Übersicht:** Neuer Tab für aktive Downloads, Historie und Warteschlange.<br>• **Kontrolle:** Downloads pausieren, abbrechen oder priorisieren.<br>• **Duplikat-Schutz:** Eine lokale Datenbank verhindert doppelte Downloads. |
| **📂 Organisation** | • **Metadaten (NFO):** Generiert NFO-Dateien für perfekte Integration in Jellyfin/Kodi.<br>• **Streaming (.strm):** Optional nur verknüpfen statt herunterladen (spart Speicher).<br>• **Extras:** Separate Steuerung für Trailer, Interviews und Bonusmaterial.<br>• **MediathekViewDL-Metadaten:** Betten einen JSON-Block mit ID, Download-URL, Video-URLs, Untertitel-URL, Originaltitel, Original-Topic, Staffel-/Episodennummer (sowie absoluter Episodennummer) und Beschreibung in `.mkv`-Dateien (Matroska via ffmpeg) bzw. als Kommentar in `.strm`-Dateien ein. |

---

## 🚀 Installation

### 📦 Via Plugin Repository (Empfohlen)

Die einfachste Methode. Updates erfolgen automatisch über Jellyfin.

1.  Öffnen Sie in Jellyfin: **Dashboard** -> **Plugins** -> **Repositories**.
2.  Klicken Sie auf **(+) Repository hinzufügen**.
3.  Tragen Sie folgenden Namen und URL ein:
    *   **Name:** `MediathekViewDL` (oder beliebig)
    *   **Repository-URL:**
        ```url
        https://raw.githubusercontent.com/CuriousApe2020/jellyfin-plugin-manifest/main/manifest.json
        ```
4.  Installieren Sie das Plugin nun über den **Katalog** und starten Sie Jellyfin neu.

### 🛠️ Manuell (Für Entwickler)
<details>
<summary><strong>🔽 Details</strong></summary>
<br>

1.  **Repository klonen:**
    ```bash
    git clone https://github.com/CuriousApe2020/jellyfin-plugin-MediathekViewDL.git
    cd jellyfin-plugin-MediathekViewDL
    ```
2.  **Bauen:**
    ```bash
    dotnet build
    ```
3.  **Installieren:**
    *   Erstellen Sie einen Ordner `MediathekViewDL` im `plugins`-Ordner Ihrer Jellyfin-Installation.
    *   Kopieren Sie **alle Dateien** aus `bin/Debug/net10.0` (oder `Release`) in diesen Ordner.
4.  **Neustart:** Starten Sie den Jellyfin-Server neu.
</details>

---

## 🧙 Einrichtungs-Assistent

Bei einer **Neuinstallation** öffnet sich nach dem ersten Aufruf der Konfigurationsseite automatisch ein Einrichtungs-Assistent, der Sie in sieben kurzen Schritten durch die wichtigsten Einstellungen führt:

1. **Willkommen** – Kurze Einführung in das Plugin.
2. **Standard-Pfade** – Legen Sie fest, wo Serien, Filme und ggf. temporäre Downloads gespeichert werden.
3. **Speicher sparen** – Wählen Sie, ob neue Abos standardmäßig als `.strm`-Streamlinks statt als kompletter Videodatei gespeichert werden sollen (spart Speicher, benötigt aber Internet beim Abspielen).
4. **Live-TV (optional)** – Fügt den Zapp Tuner und/oder den Zapp Guide-Provider zur Jellyfin-Live-TV-Verwaltung hinzu.
5. **Erstes Abo (optional)** – Legt direkt ein erstes Abonnement mit Sender und Suchbegriff an.
6. **Tab-Tour** – Erklärt die fünf Tabs der Konfigurationsseite (Suche, Einstellungen, Abos, Downloads, Logs).
7. **Fertig** – Speichert den Status und schließt den Assistenten.

Den Assistenten können Sie jederzeit über die Schaltfläche **🧙 Einrichtungs-Assistent** im Kopfbereich der Konfigurationsseite erneut starten – auch nachdem Sie ihn bereits abgeschlossen oder übersprungen haben. Der Status wird in der Plugin-Konfiguration (`WizardCompleted`) gespeichert.

---

## ⚙️ Konfiguration & Nutzung

Das Plugin fügt einen neuen Menüpunkt im Hauptmenü sowie eine Konfigurationsseite im Dashboard hinzu.

### 🔍 Manuelle Suche
Hier können Sie gezielt nach Sendungen suchen, Downloads sofort starten oder Suchfilter direkt in ein Abo umwandeln.

<img src="Images/ManuelleSuche.png" width="800" alt="Manuelle Suche">

*   **Direkt-Download:** Startet den Download sofort.
*   **In Abo übernehmen:** Erstellt aus der aktuellen Suche ein dauerhaftes Abonnement.
*   **Ausschluss-Filter (NICHT):** Durch Voranstellen eines Ausrufezeichens (z. B. `!Wetter`) können Begriffe von der Suche ausgeschlossen werden.

<details>
<summary><strong>🔽 Erweiterter Download (Optionen)</strong></summary>
<br>
Über "Erweiterter Download" können Pfad, Dateiname und Untertitel-Optionen individuell angepasst werden.

<img src="Images/ManuellerDownloadErweitert.png" width="600" alt="Erweiterter Download">
</details>

### 🛠 Allgemeine Einstellungen
(Tab: *Einstellungen*)

Hier konfigurieren Sie das globale Verhalten des Plugins. Die Einstellungen sind in logische Gruppen (Pfade, Download, Suche, Netzwerk, Abo-Standardwerte, Wartung) unterteilt.
<details>
<summary><strong>🔽 Allgemeine Einstellungen (Bild)</strong></summary>
<br>

<img src="Images/Einstellungen.png" width="800" alt="Einstellungen">
</details>

| Einstellung | Beschreibung |
| :--- | :--- |
| **Pfade-Einstellungen** | Definieren Sie getrennte Standardpfade für Serien und Filme (Abonnements vs. Manuell). |
| **Temporärer Download-Pfad** | Ein optionaler Ordner zum Zwischenspeichern von Downloads (schont SSDs). |
| **Abo-Standardwerte** | Legen Sie fest, mit welchen Einstellungen neue Abonnements initial erstellt werden. |
| **Wartung** | Aktiviert die automatische Bereinigung ungültiger `.strm`-Dateien (Link-Check). |
| **Suchtiefe & Seitengröße** | Konfigurieren Sie, wie viele Ergebnisse pro API-Anfrage geladen werden und wie viele Seiten maximal durchsucht werden sollen (optimiert die Geschwindigkeit vs. Vollständigkeit). |
| **Untertitel herunterladen** | Aktiviert den automatischen Untertitel-Download. Wo Sprache und Art bekannt sind, werden alle passenden Untertitel als eigene Dateien geladen (`Folge.deu.vtt`, `Folge.deu.sdh.vtt` für Hörgeschädigte, `Folge.eng.forced.vtt`): die Spuren im Stream (arte), alle Untertitel, die ARD zu einer Sendung führt (`normal`, `closed-captions`, `forced`), und ZDF-Untertitel (im Dateinamen als `hoh` gekennzeichnet). Welche Sprachen, legt jedes Abo fest, Untertitel für Hörgeschädigte der Reiter *Barrierefreiheit*. Untertitel anderer Sender ohne solche Angaben werden wie bisher immer geladen. |
| **Minimaler freier Speicherplatz** | Stoppt Downloads bei wenig Speicherplatz (konfigurierbar). |
| **Maximale Bandbreite** | Begrenzung in MBit/s (0 = unbegrenzt). |
| **Parallele Downloads** | Anzahl der gleichzeitig laufenden Downloads (1–10, Standard: 1). |
| **Bibliotheks-Scan** | Aktualisiert die Jellyfin-Bibliothek automatisch nach fertigen Downloads. |
| **MediathekViewWeb API Base-URL** | Basis-URL des MediathekViewWeb Servers (ohne `/api`, die wird automatisch ergänzt). Leer lassen für den Standard (`https://mediathekviewweb.de`). Kann z. B. auf einen lokalen Testserver (`http://localhost:8000`) gesetzt werden, um neue Backend-Features von MediathekViewWeb zu testen. Über den 🔌-Button neben dem Feld wird die Verbindung geprüft (`<Base-URL>/stats` muss mit 200 und "Server is up and running" antworten). |
| **TMDB-API-Schlüssel** | Nur für Abos mit eingetragener TMDB-Serie (siehe [TMDB-Episodenbilder & Beschreibungen](#-tmdb-episodenbilder--beschreibungen-nach-sendedatum)). API-Schlüssel (v3) oder Lesezugriffs-Token (v4), kostenlos bei themoviedb.org → Einstellungen → API. |
| **Zapp API Base-URL** | Basis-URL der Zapp API (ohne `/v1`, die wird automatisch ergänzt). Leer lassen für den Standard (`https://api.zapp.mediathekview.de`). Kann z. B. auf einen lokalen Testserver (`http://localhost:3000`) gesetzt werden, um neue Backend-Features der Zapp API zu testen. |

### 📺 Abonnements (Automatische Downloads)
(Tab: *Abo Verwaltung*)

Das Herzstück des Plugins. Hier definieren Sie, was regelmäßig gesucht wird.

<img src="Images/Abos.png" width="800" alt="Abo Übersicht">

<details>
<summary><strong>🔽 Abo-Editor Ansicht (Screenshot)</strong></summary>
<br>
<img src="Images/AbosBearbeiten.png" width="800" alt="Abo Editor">
</details>

<details>
<summary><strong>🔽 Klicken für Details zu allen Abo-Optionen (Tabelle)</strong></summary>

| Option | Beschreibung |
| :--- | :--- |
| **Name** | Der Name des Abos. Bestimmt den Unterordner für die Serie im Zielverzeichnis. |
| **Virtuell (nur Kanal)** | Markiert das Abo als *virtuell*. Es werden **keine Dateien heruntergeladen** und **keine STRMs erstellt**. Die Sendungen erscheinen stattdessen im Jellyfin-**Kanal** *Mediathek (Virtual) [CuriousApe2020 Fork]* und werden bei der Wiedergabe direkt aus der Mediathek gestreamt. Ideal, um Speicherplatz zu sparen und trotzdem bequem durch die Inhalte zu browsen. |
| **Suchanfragen** | Eine oder mehrere Suchkriterien (Titel, Thema, Sender). <br>• **Ausschluss (NOT):** Klicken Sie auf die `NOT`-Schaltfläche im Abo-Editor, um einen Begriff auszuschließen (rot markiert). Ergebnisse mit diesem Begriff werden ignoriert. |
| **Download-Pfad** | Überschreibt den globalen Standard-Download-Pfad nur für dieses Abo. |
| **Min. / Max. Dauer** | Filtert Ergebnisse anhand der Dauer (in Minuten). |
| **Min. / Max. Datum** | Filtert Ergebnisse anhand des Sendedatums. |
| **Staffeln bei arte** | MediathekView liefert arte-Serien ohne Staffel im Titel ("... - (1/8)" für jede Staffel). Das Plugin liest Staffel und Folge dann aus arte's Seitenadresse (`...-staffel-3-1-8/`), damit jede Staffel ihre eigene Datei bekommt (`S03E01`). |
| **Nur Serien herunterladen** | Lädt nur Inhalte, bei denen Staffel und Episode (SxxExx) erkannt wurden (`EnforceSeriesParsing`). |
| **Absolute Nummerierung erlauben** | Erlaubt Episoden wie "Episode 5" statt "S01E05". (Nur aktiv wenn "Nur Serien" aktiv). |
| **Metadaten (.nfo) erstellen** | Generiert NFO-Dateien mit Beschreibungen und Tags für Jellyfin/Kodi. Enthält auch das Sendedatum (`<aired>`). |
| ↳ **TMDB-Serie (ID oder Link)** | Ergänzt neue Folgen aus TMDB, zugeordnet über das **Sendedatum** statt über Staffel/Folge: Episodenbild (`-thumb.jpg`) und, nur wenn die Mediathek keine liefert, die Beschreibung. Siehe [TMDB-Episodenbilder & Beschreibungen](#-tmdb-episodenbilder--beschreibungen-nach-sendedatum). |
| **Sprachfassungen** (Reiter *Download*) | Entscheidet, welche Sprachfassungen überhaupt gespeichert werden: *Alle Sprachen* (Standard) oder *Nur bestimmte Sprachen* mit einer Liste von ISO-Codes (`deu, eng`). Der Filter gilt auch für die Hauptspur - ist deren Sprache nicht dabei, wird die passende Fassung als Video geladen, und findet sich keine, wird die Sendung übersprungen. Ohne erkennbare Sprache gilt eine Hauptspur als Deutsch. |
| ↳ **Fehlende Tonspuren finden** | Erkennt weitere Sprachfassungen am URL-Muster (ARD) und baut ihre Tonspur synchron ins Video ein (siehe [Sprachfassungen synchron](#-sprachfassungen-synchron)). |
| ↳ **Verwandte Suchtreffer mit zusätzliche Tonspuren finden** | Führt eigenständige Suchtreffer derselben Folge (arte, ZDF/ZDFneo/3sat) als zusätzliche Tonspur zusammen - synchron ins Video eingebaut. |
| ↳ **Sprachfassungen nachträglich hinzufügen** | Baut eine später auftauchende Fassung als Tonspur synchron in die vorhandene Folge ein. Setzt die erweiterte Duplikaterkennung voraus - fehlt sie, meldet sich ein Hinweisfenster und das Abo lässt sich nicht speichern. |
| ↳ **Wenn die OV-Sprache nicht bestimmbar ist** | Manche Sender nennen die Sprache nie (ARD/ONE meldet nur `ov`). Wahlweise: einen ISO-Code verwenden, als `und` speichern oder die Spur nicht speichern. |
| ↳ **Sprachcodes nachtragen** | Benennt vorhandene `*.und.mka` um und taggt sie neu, sobald die Sprache bekannt wird - auch wenn der Sender sie erst bei einer Neuausstrahlung nennt. |
| **Untertitel für Gehörlose und Schwerhörige** (Reiter *Barrierefreiheit*) | Lädt Untertitel mit Geräuschen und Musik als `Folge.deu.sdh.vtt` - erkannt bei arte, ARD (`closed-captions`) und ZDF (praktisch alle ZDF-Untertitel). Standardmäßig an; ausgeschaltet fehlen bei ZDF und oft bei arte die deutschen Untertitel ganz. Auch als Abo-Standardwert einstellbar. |
| **Audiodeskription / Klare Sprache** (Reiter *Barrierefreiheit*) | Zwei getrennte Schalter, beide standardmäßig aus; jeder klappt sein eigenes Untermenü mit den drei Erkennungs-Optionen auf (URL-Muster, verwandte Suchtreffer, nachträgliches Hinzufügen). So lässt sich die eine Fassung suchen, ohne die andere mitzunehmen. Sind beide aus, werden solche Fassungen übersprungen. |
| **Nur wenn diese Tonspur verfügbar ist** (Reiter *Suche*) | Lädt nur Titel, die eine Tonspur in einer der angegebenen Sprachen haben (mehrere mit Komma). |
| **Untertitel-Sprachen** (Reiter *Download*) | Welche Untertitel mit bekannter Sprache (arte, ARD, ZDF) geladen werden: *Nur Untertitel zu den Tonspuren* (Standard) oder *Zusätzlich diese Sprachen* mit einer Liste von ISO-Codes, z.B. `deu`, damit es zu jeder Originalversion auch deutsche Untertitel gibt - falls vorhanden. Auch als Abo-Standardwert einstellbar. arte-Fassungen mit eingebrannten Untertiteln ("mit Untertitel") werden übersprungen, wenn dieselbe Fassung ohne eingebrannte Untertitel ebenfalls angeboten wird. |
| **Streaming (.strm) verwenden** | Speichert keine Videodatei, sondern nur eine Textdatei, die auf den Online-Stream verweist. |
| **Vollständiges Video für sek. Audio** | Lädt das komplette Video, auch wenn es eine andere Sprache als Deutsch hat (sonst nur Audio-Extrakt). (Nicht bei .strm). |
| **Nicht-Episoden als Extras** | Behandelt Videos ohne Episodennummer als Bonusmaterial. |
| ↳ **Trailer speichern** | Speichert Trailer. |
| ↳ **Interviews speichern** | Speichert Interviews. |
| ↳ **Generische Extras speichern** | Speichert sonstige Extras. |
| ↳ **Extras als Stream (.strm)** | Speichert Extras nur als Verknüpfung (spart Speicher). |
| **Audiodeskription erlauben** | Lädt auch Versionen mit Bildbeschreibung herunter. |
| **Gebärdensprache erlauben** | Lädt auch Versionen mit Gebärdensprache herunter. |
| **Erweiterte Duplikaterkennung** | Scannt das Zielverzeichnis physisch nach vorhandenen Dateien (SxxExx), um Doppelte zu vermeiden. |
| **Qualität automatisch verbessern** | Ersetzt eine bereits geladene Folge, sobald sie in höherer Auflösung erreichbar ist (z.B. wenn die HD-Datei beim ersten Download nicht erreichbar war). **Gleich lang** (höchstens 1 Bild Unterschied, Bildrate aus der Datei): Video und Tonspur-Dateien werden ersetzt; Untertitel-Dateien und in der `.mkv` Eingebettetes (Untertitel, Anhänge, eingebaute Sprachfassungen, selbst hinzugefügte Spuren) bleiben. **Andere Länge**: die bessere Fassung kommt als neue Version neben die alte (`Film - 1080p.mkv`), mit allen Sprachen der alten - jede neu mit dem neuen Video [synchronisiert](#-sprachfassungen-synchron), die Länge muss also nicht passen - und Untertiteln nach den aktuellen Einstellungen des Abos. Kam alles mit und gehört nichts Fremdes zur alten Fassung, ersetzt die neue sie und übernimmt ihre Namen; nicht mehr gewünschte Untertitel des Plugins entfallen. Wird eine Sprache nicht mehr angeboten oder liegt etwas daneben, das sich nicht neu laden lässt (eigene Untertitel-Dateien, selbst eingebaute Spuren), bleiben **beide Versionen**: bei Filmen wird die alte in `Film - 720p.*` umbenannt, damit Jellyfin die bessere zuerst zeigt; bei Folgen gruppiert Jellyfin nach der Folgennummer. Schlägt etwas fehl, werden die neuen Dateien entfernt und die alte bleibt unverändert. Eine Fassung, die mehr als eine Minute kürzer ist, wird nicht verwendet. Wurde eine Folge nicht ersetzt, prüft das Plugin sie nach einer Woche erneut (war die bessere Fassung nicht erreichbar oder brach der Download ab: nach einem Tag; nach einem Neustart von Jellyfin wird alles beim nächsten Lauf neu geprüft). Dabei werden auch [versetzte Tonspur-Dateien repariert](#-sprachfassungen-synchron). Auch Sendungen, die der Sender neu veröffentlicht hat (neue ID und Adressen), werden erkannt - am Zielpfad, wenn dort eine Datei dieses Abos liegt; dann entscheidet die gemessene Auflösung. Nur bei *Höchste zuerst*, nicht bei `.strm`. Standardmäßig aus, auch als Abo-Standardwert einstellbar. |
| **Bevorzugte Reihenfolge** | Legt fest, welche Auflösung bevorzugt wird: *Höchste zuerst* (Standard) oder *Niedrigste zuerst* (spart Speicherplatz). |
| **Min. / Max. Auflösung** | Legt den zulässigen Auflösungsbereich fest (2160p/4K bis 144p). Streams außerhalb des Bereichs werden übersprungen. Für jeden Stream wird die reale Auflösung per ffmpeg ermittelt (verlangsamt den Scan leicht; prüft automatisch, ob die URL noch gültig ist). |
| ↳ **Streng** | Überspringt Streams, deren Auflösung nicht ermittelt werden konnte. Andernfalls wird eine Schätzung anhand der Ziel-Qualität (1080p/720p/480p) verwendet. (Nur aktiv wenn Min. oder Max. Auflösung gesetzt). |
| **Datum/Uhrzeit im Titel** | Hängt das Datum oder die Uhrzeit an den Titel an (ideal für News/Daily). |
| **Abo prüfen (Dry Run)** | Testet die Sucheinstellungen, ohne Dateien herunterzuladen. |

</details>

#### 🎧 Sprachfassungen synchron

Sprachfassungen eines Films kommen in den Mediatheken oft als eigene Einträge, z.B. "Film" und "Film (Originalversion)" - mit eigenem Video, das vorn ein paar Sekunden mehr haben (Senderlogo, längerer Vorspann) oder anders geschnitten sein kann. Damit jede gewünschte Sprache synchron zum Bild läuft:

1. Die Sprachfassung wird komplett geladen und über die **Szenenwechsel** mit dem Video verglichen - am Anfang, bei einem und zwei Dritteln und am Ende. Die Schnitte liegen in allen Sprachfassungen auf denselben Bildern; die Verschiebung, die sie deckt, ist der Versatz (bildgenau).
2. **Ein Versatz für den ganzen Film** (auch 0): die Tonspur wird um ihn verschoben **in die `.mkv` eingebaut**, ohne Neukodierung - eingebaut, weil Jellyfin eine separate `.mka` immer bei 0 beginnen lässt und ein Versatz darin verloren ginge. Die Spur trägt Sprache, das Kennzeichen Originalfassung bzw. Audiodeskription und die Quelle.
3. **Anders geschnitten** oder **nicht messbar**: die Sprachfassung bleibt als **eigenes Video** daneben, z.B. `Film - Englisch.mkv`. Jellyfin zeigt sie als Version desselben Films bzw. derselben Folge - die Sprache wählt man beim Abspielen über die Version.

Bei eingeschalteter **Qualität automatisch verbessern** werden außerdem `.eng.mka`-Dateien früherer Versionen geprüft - auch von Sendungen, die nicht mehr in der Mediathek stehen (als Auftrag in der Download-Warteschlange):

* Zuerst **über den Ton**, nur mit den Dateien auf der Platte: Musik und Geräusche sind in allen Sprachfassungen gleich, nur die Stimmen unterscheiden sich. Wo etwas einsetzt (Musik, eine Tür, ein Schuss), springt die Lautstärke in beiden Spuren im selben Moment; verglichen wird am Anfang, bei einem und zwei Dritteln und am Ende. Es wird **nichts heruntergeladen**.
* Nur wenn der Ton keinen eindeutigen, überall gleichen Versatz ergibt und die Sendung noch angeboten wird: **über das Bild**, in der kleinsten Qualitätsstufe und in kurzen Abschnitten von den Servern des Senders gelesen (grob 100-150 MB pro Spur).
* Passt ein Versatz, wird die vorhandene Datei verschoben in die `.mkv` eingebaut (ohne erneuten Download); ist die Fassung anders geschnitten, kommt sie als eigenes Video. Ließ sich nichts messen, bleibt die Datei und wird nach einer Woche erneut geprüft.

#### 🖼️ TMDB-Episodenbilder & Beschreibungen (nach Sendedatum)

Für tägliche Sendungen wie *Bares für Rares*, deren Bibliothek **Staffel = Kalenderjahr** zählt (`Staffel 2025`, `S2025E088`), während TMDB fortlaufend zählt (*Season 16*) und die Staffelgrenzen nicht auf den 1. Januar legt. Jellyfins eigener TMDB-Abgleich über Staffel/Folge findet dann die falschen Folgen. Stattdessen holt das Plugin die Daten selbst, **über das Sendedatum**, und legt sie lokal ab:

* **Episodenbild:** `<Videoname>-thumb.jpg` neben dem Video.
* **Beschreibung:** Die Beschreibung der Mediathek (ZDF) hat Vorrang. Die TMDB-Beschreibung wird nur eingetragen, wenn die Mediathek keine liefert.
* **Staffel/Folge** in Dateiname und `.nfo` bleiben unverändert.
* Senden an einem Tag mehrere Folgen, entscheidet der Titel. Ist auch der nicht eindeutig, wird lieber nichts übernommen als etwas Falsches.
* TMDB trägt neue Folgen oft erst Tage nach der Ausstrahlung ein. Wurde eine Folge vorher geladen, bleibt sie zunächst ohne Bild. Das Skript unten holt das nach.

**Einrichtung:**

1. *Einstellungen → Netzwerk:* **TMDB-API-Schlüssel** eintragen.
2. Im Abo: *Metadaten → NFO Dateien erstellen* aktivieren und bei **TMDB-Serie** die ID oder den Link der Serie eintragen (z. B. `https://www.themoviedb.org/tv/12345-…`).
3. In Jellyfin: *Dashboard → Bibliotheken → (Serien-Bibliothek) → Verwalten*:
   * Bei **Episoden-Metadaten-Downloader** „TheMovieDb“ **abwählen**.
   * Bei **Episoden-Bildabrufer** „TheMovieDb“ **abwählen**.
   * Bei **Serie** TMDB aktiviert lassen (Poster, Serienbeschreibung).

   Hinweis: Diese Einstellung gilt für die ganze Bibliothek. Sollen andere Serien weiter Episodendaten aus TMDB bekommen, *Bares für Rares* in eine eigene Bibliothek legen.

**Bereits vorhandene Folgen** ergänzt das Skript `Tools/tmdb_backfill.py` (Python 3.9+, ohne zusätzliche Pakete). Es trägt fehlende Sendedaten, leere Beschreibungen und fehlende Bilder nach:

```bash
export TMDB_API_KEY="dein-schlüssel"
```

```bash
python3 Tools/tmdb_backfill.py "/pfad/zu/Bares für Rares" --series 12345 --dry-run
```

Ohne `--dry-run` werden die Dateien geschrieben. Mit `--overwrite-plot` wird auch eine vorhandene Beschreibung durch die von TMDB ersetzt. Danach in Jellyfin die Serie mit *Metadaten aktualisieren → Nach fehlenden Metadaten suchen* neu einlesen.

### 📥 Downloads
(Tab: *Downloads*)

Behalten Sie den Überblick über laufende und vergangene Downloads.

<img src="Images/Downloads.png" width="800" alt="Downloads Übersicht">

*   **Aktive Downloads:** Zeigt den aktuellen Fortschritt, Status und Geschwindigkeit. Laufende Downloads können hier abgebrochen werden.
*   **Historie:** Eine Liste der erfolgreich abgeschlossenen Downloads.
*   **Herkunft:** Jeder Eintrag zeigt, aus welchem Abo er stammt (`Abo: <Name>`), ob er manuell gestartet wurde (`Manuell`) oder ob sein Abo inzwischen gelöscht ist (`Gelöschtes Abo`).
*   **Livestreams:** Zeigt eine Sendung noch auf einen Livestream statt auf eine Aufzeichnung (typisch für angekündigte Sport-Übertragungen), wird sie übersprungen statt endlos mitgeschnitten - sonst würde sie die Warteschlange blockieren. Der nächste Abo-Lauf versucht es erneut; nach der Sendung steht meist die Aufzeichnung bereit.
*   **ZDF-Server:** ZDF liefert dieselben Dateien über zwei Server (`rodlzdf` und `nrodlzdf`). Fehlt eine Datei auf einem davon, wird zuerst der andere Server versucht, bevor auf eine niedrigere Qualität ausgewichen wird.

### 📋 Logs
(Tab: *Logs*)

Zeigt die Server-Logs an, gefiltert auf Plugin-Einträge.

<details>
<summary><strong>🔽 Logs Ansicht (Bild)</strong></summary>
<br>

<img src="Images/Logs.png" width="800" alt="Logs Übersicht">
</details>

*   **Log-Datei Auswahl:** Wählen Sie eine beliebige Log-Datei aus dem Dropdown (sortiert nach Änderungsdatum).
*   **Nur MediathekViewDL:** Standardmäßig aktiv — filtert Einträge, die den Plugin-Namespace enthalten.
*   **Suche:** Durchsuchen Sie die geladenen Einträge (case-insensitive). Mit der Regex-Checkbox können reguläre Ausdrücke verwendet werden.
*   **Auto-Scroll:** Hält den automatischen Scroll nach unten beim Aktualisieren bei.
*   **Auto-Update (5s):** Aktualisiert den Log-Inhalt alle 5 Sekunden automatisch.
*   **Kopieren:** Kopiert alle sichtbaren (gefilterten) Einträge in die Zwischenablage.
*   **Doppelklick:** Kopiert einen einzelnen Log-Eintrag (inkl. Stack-Trace) in die Zwischenablage.

---

## ❤️ Danksagung & Disclaimer

*   **Danke:** Ein großer Dank geht an das Team von [MediathekViewWeb.de](https://mediathekviewweb.de/) für die Bereitstellung der API, ohne die dieses Plugin nicht möglich wäre.
*   **Disclaimer:** Dieses Plugin dient der Automatisierung des Zugriffs auf öffentlich verfügbare Inhalte. Bitte beachten Sie die Nutzungsbedingungen der jeweiligen Sender und Mediatheken. Die Nutzung erfolgt auf eigene Gefahr.

---
## Letze Anpassung der Readme
* Plugin: v0.0.0.47 (Fork)
