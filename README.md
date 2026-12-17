# 📺 CuriousApes-MediathekView-Downloader (Jellyfin Plugin)

**Ein Jellyfin-Plugin zum Suchen und Herunterladen von Inhalten aus den öffentlich-rechtlichen Mediatheken (ARD, ZDF, arte, 3sat …).**

Das Plugin bindet die [MediathekViewWeb-API](https://mediathekviewweb.de/) in Jellyfin ein: Sendungen suchen, abonnieren und automatisch herunterladen, mit Metadaten, Untertiteln und Vorschaubildern, sauber einsortiert in die Medienbibliothek.

---

## 🧪 Über diesen Fork

> [!WARNING]
> **Entwicklungsversion – dauerhaft im Alpha-Stadium.** Dieser Fork wird laufend weiterentwickelt; neue Versionen erscheinen oft mehrmals pro Woche als *Pre-Release* (`0.0.0.x`). Funktionen können sich ändern, und es können Fehler auftreten. Bitte vorher ein Backup der Bibliothek anlegen und neue Versionen im Blick behalten.

Dies ist ein Fork von **[CatNoir2006/jellyfin-plugin-MediathekViewDL](https://github.com/CatNoir2006/jellyfin-plugin-MediathekViewDL)**. Er enthält alle Funktionen des Originals und darüber hinaus vieles, was im Original (noch) nicht enthalten ist – vor allem rund um **Sprachfassungen, Tonspuren, Untertitel und Qualität** (siehe [Was dieser Fork zusätzlich kann](#-was-dieser-fork-zusätzlich-kann)). Fehlerbehebungen gebe ich als Pull Requests an das Original zurück; mehrere sind dort bereits übernommen.

**Ausprobieren ausdrücklich erwünscht!** Ich freue mich über jedes Feedback – Fehlerberichte, Ideen und Erfahrungen gerne als [Issue in diesem Repository](https://github.com/CuriousApe2020/jellyfin-plugin-MediathekViewDL/issues). Bei Fehlern hilft ein Auszug aus dem Log sehr (Tab *Logs* → *Kopieren*).

---

## 📑 Inhalt

*   [🧪 Über diesen Fork](#-über-diesen-fork)
*   [✨ Features](#-features)
    *   [Was dieser Fork zusätzlich kann](#-was-dieser-fork-zusätzlich-kann)
*   [🚀 Installation](#-installation)
*   [🧭 Einrichtungs-Tour](#-einrichtungs-tour)
*   [⚙️ Konfiguration & Nutzung](#-konfiguration--nutzung)
    *   [Manuelle Suche](#-manuelle-suche)
    *   [Allgemeine Einstellungen](#-allgemeine-einstellungen)
    *   [Abonnements (Automatische Downloads)](#-abonnements-automatische-downloads)
    *   [Sprachfassungen synchron](#-sprachfassungen-synchron)
    *   [Downloads](#-downloads)
    *   [Logs](#-logs)
    *   [Metadatenprovider](#-metadatenprovider)
    *   [Untertitelprovider](#-untertitelprovider)
*   [❤️ Danksagung & Disclaimer](#-danksagung--disclaimer)

---

## ✨ Features

**Grundfunktionen** (wie im Original):

| Bereich | Funktionen |
| :--- | :--- |
| **🔎 Suche & Abos** | • **Automatische Downloads:** Neue Folgen abonnierter Sendungen werden regelmäßig geladen.<br>• **Manuelle Suche:** Die gesamte Mediathek direkt in Jellyfin durchsuchen und Downloads starten.<br>• **Filter:** Nach Thema, Sender, Titel, Dauer und Datum; Begriffe lassen sich ausschließen. |
| **💾 Download-Manager** | • **Übersicht:** Aktive Downloads, Warteschlange und Verlauf; Downloads lassen sich abbrechen.<br>• **Parallele Downloads**, Bandbreitenbegrenzung, Mindest-Speicherplatz.<br>• **Duplikat-Schutz:** Eine lokale Datenbank und optional ein Blick ins Zielverzeichnis verhindern doppelte Downloads. |
| **📂 Organisation** | • **Metadaten (NFO)** für Jellyfin/Kodi.<br>• **Streaming (.strm):** Nur verknüpfen statt herunterladen.<br>• **Virtuelle Abos:** Sendungen erscheinen als Jellyfin-Kanal und werden beim Abspielen direkt gestreamt.<br>• **Extras:** Trailer, Interviews und Bonusmaterial getrennt steuerbar.<br>• **Eingebettete Metadaten** (ID, Adressen, Titel, Sender, Sendedatum …) in `.mkv`/`.strm`. |
| **🏷️ Jellyfin-Anbieter** | • **Metadatenprovider** für Serien, Episoden und Filme.<br>• **Untertitelprovider** für die WebVTT-Untertitel der Sender. |
| **📡 Live-TV** | Zapp-Tuner und -Programmführer für die Live-Streams der Sender. |

### 🍴 Was dieser Fork zusätzlich kann

| Bereich | Zusätzlich im Fork |
| :--- | :--- |
| **🎧 Sprachfassungen & Tonspuren** | • **Alle Sprachen in einer Datei:** Originalfassungen, Audiodeskription und klare Sprache werden als zusätzliche Tonspur ins Video eingebaut – erkannt am URL-Muster (ARD) und an verwandten Suchtreffern über Sender hinweg (arte, ZDF/ZDFneo/3sat).<br>• **Bildgenau synchron:** Jede Sprachfassung wird über Szenenwechsel bzw. den Ton mit dem Video abgeglichen und mit dem gemessenen Versatz ohne Neukodierung eingebaut; anders geschnittene Fassungen bleiben als eigene Version (`Film - Englisch.mkv`). Siehe [Sprachfassungen synchron](#-sprachfassungen-synchron).<br>• **Echte Originalsprache** bei ARD und arte statt nur „OV“; Regeln für nicht bestimmbare Sprachen und nachträgliches Benennen von `*.und.mka`.<br>• **Sprachauswahl pro Abo:** Nur bestimmte Sprachen behalten, nur Titel mit einer bestimmten Tonspur laden.<br>• **Nachträglich ergänzen:** Später auftauchende Fassungen werden in vorhandene Folgen eingebaut, ein fremdsprachiges Video durch die deutsche Fassung ersetzt (der alte Ton bleibt erhalten), und auf Wunsch wird die Mediathek gezielt nach Sprachfassungen vorhandener Videos durchsucht.<br>• **Reparatur:** Versetzte Tonspur-Dateien älterer Versionen werden geprüft und synchron eingebaut – auch für Sendungen, die nicht mehr angeboten werden. |
| **💬 Untertitel** | • **Alle passenden Untertitel** mit Sprache und Art im Namen (`.deu.vtt`, `.deu.sdh.vtt` für Hörgeschädigte, `.eng.forced.vtt`) – bei arte auch aus dem Stream.<br>• **Untertitel-Sprachen pro Abo**, z.B. deutsche Untertitel zu jeder Originalfassung.<br>• **TTML weglassen**, wenn es denselben Untertitel als WebVTT gibt; arte-Fassungen mit eingebrannten Untertiteln werden übersprungen.<br>• Untertitelprovider bietet nur Treffer passender Länge an. |
| **📈 Qualität & Versionen** | • **Qualität automatisch verbessern:** Bereits geladene Folgen werden ersetzt, sobald eine höhere Auflösung erreichbar ist – inklusive aller Sprachen und Untertitel; passt die Länge nicht, bleibt die alte Fassung als eigene Version.<br>• **Abgerissene Downloads** werden fortgesetzt, zu kurze Dateien erkannt und neu geladen; ZDF-Ersatzserver und Livestream-Erkennung. |
| **🗂️ Dateien & Duplikate** | • **Duplikate am Sendedatum erkennen** – für Sendungen, deren Wiederholungen mit neuer Nummer zurückkommen (z.B. *Bares für Rares*).<br>• **Titel bereinigen**, fester **Zusatz am Dateinamen**, **dreistellige Folgennummern**, **Wochenend-Sendungen überspringen**, **Staffeln bei arte** aus der Seitenadresse.<br>• Sendedatum (`<aired>`) in der NFO, Datum/Uhrzeit im Titel in deutscher Zeit. |
| **🖼️ Bilder** | • **Vorschaubild des Senders** als `-thumb.jpg` neben dem Video.<br>• **Bild-Downloader** in Jellyfin: liefert das Senderbild auch für ältere Folgen und fremde Dateien. |

---

## 🚀 Installation

**Voraussetzungen:** Jellyfin **12** (Plugin-ABI 12.0). ffmpeg bringt Jellyfin selbst mit.

> [!IMPORTANT]
> **Eine vorhandene Installation des Originals wird nicht beschädigt.** Der Fork ist ein eigenständiges Plugin mit eigener Plugin-ID, eigenem Ordner, eigenen Einstellungen, eigener Datenbank (Abos, Download-Verlauf) und eigenen Schnittstellen. Installieren, Aktualisieren oder Entfernen des Forks lässt Einstellungen, Abos und Verlauf des Originals unverändert – umgekehrt werden sie aber auch **nicht übernommen** und müssen im Fork neu angelegt werden. Bereits vorhandene Dateien erkennt die erweiterte Duplikaterkennung im Zielordner.
>
> **Der Parallelbetrieb beider Plugins ist weder vorgesehen noch getestet.** Bekannte Überschneidungen: Beide melden sich in Jellyfin als Anbieter „MediathekViewWeb“ und als Live-TV-Tuner „Zapp“ an, und jedes räumt beim Start temporäre Dateien (`*.mvdl-tmp`) auch des anderen weg. Bitte immer nur eines der beiden aktiv haben – das andere unter *Dashboard → Plugins* deaktivieren oder deinstallieren.

### 📦 Über das Plugin-Repository (empfohlen)

Updates erscheinen dann automatisch in Jellyfin.

1.  In Jellyfin **Dashboard → Plugins → Repositories** öffnen.
2.  **(+) Repository hinzufügen** und eintragen:
    *   **Name:** `CuriousApes-MediathekView-Downloader` (oder beliebig)
    *   **Repository-URL:**
        ```url
        https://raw.githubusercontent.com/CuriousApe2020/jellyfin-plugin-manifest/main/manifest.json
        ```
3.  Im **Katalog** das Plugin **CuriousApes-MediathekView-Downloader** installieren.
4.  Jellyfin neu starten. Danach erscheint das Plugin im Hauptmenü; beim ersten Öffnen startet die [Einrichtungs-Tour](#-einrichtungs-tour).

Neue Versionen werden als Update angeboten. Da es sich um eine Entwicklungsversion handelt, lohnt ein Blick in die [Releases](https://github.com/CuriousApe2020/jellyfin-plugin-MediathekViewDL/releases), was sich geändert hat.

### 📁 Manuell aus einem Release

<details>
<summary><strong>🔽 Details</strong></summary>
<br>

1.  Unter [Releases](https://github.com/CuriousApe2020/jellyfin-plugin-MediathekViewDL/releases) die `.zip` der gewünschten Version herunterladen.
2.  Im `plugins`-Ordner der Jellyfin-Konfiguration einen Ordner `CuriousApes-MediathekView-Downloader` anlegen und den Inhalt der `.zip` hineinkopieren.
3.  Jellyfin neu starten.
</details>

### 🛠️ Selbst bauen (für Entwickler)

<details>
<summary><strong>🔽 Details</strong></summary>
<br>

Benötigt das .NET 10 SDK und Node.js (für die Oberfläche).

1.  **Repository klonen:**
    ```bash
    git clone https://github.com/CuriousApe2020/jellyfin-plugin-MediathekViewDL.git
    cd jellyfin-plugin-MediathekViewDL
    ```
2.  **Bauen und testen:**
    ```bash
    dotnet build -c Release
    dotnet test
    ```
3.  **Installieren:** Aus `Jellyfin.Plugin.MediathekViewDL/bin/Release/net10.0/` diese Dateien in einen Ordner `CuriousApes-MediathekView-Downloader` im `plugins`-Ordner von Jellyfin kopieren:
    *   `Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.dll`
    *   `MediathekView.Api.CuriousApe2020Fork.dll`
    *   `FuzzySharp.dll`
4.  **Neustart:** Jellyfin neu starten.
</details>

---

## 🧭 Einrichtungs-Tour

Bei einer **Neuinstallation** startet beim ersten Aufruf der Konfigurationsseite automatisch eine geführte Tour. Sie arbeitet direkt in der normalen Oberfläche statt in einem eigenen Fenster: Sie wechselt in den passenden Tab, klappt den richtigen Einstellungs-Abschnitt auf, hebt das jeweilige Feld hervor und erklärt es in einer Sprechblase. Die hervorgehobenen Felder können Sie dabei gleich ausfüllen.

1. **Einstellungen** – Standard-Pfade für Abos und manuelle Downloads, optionaler Zwischenspeicher, `.strm`-Streamlinks als Standard für neue Abos, Untertitel und Live-TV (Zapp Tuner und Guide-Provider). Mit **Speichern & weiter** werden die Einstellungen gespeichert.
2. **Erstes Abo** – Öffnet den echten Abo-Editor und erklärt Name, Suchanfragen, Speicherort, den Dry Run und das Speichern. Dieser Teil lässt sich überspringen.
3. **Rundgang** – Kurzer Blick auf die Abo-Liste, die Suche, die Downloads und die Logs.

Die Tour lässt sich jederzeit beenden und über die Schaltfläche **🧭 Einrichtungs-Tour** im Kopfbereich der Konfigurationsseite erneut starten. Ob sie schon gelaufen ist, steht in der Plugin-Konfiguration (`WizardCompleted`).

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
| **Nur an diesen Wochentagen gesendet** | Lädt nur Sendungen, die an einem der gewählten Tage gesendet wurden (deutsche Zeit), z.B. Mo–Fr für tägliche Sendungen, deren Wochenend-Termine Wiederholungen sind. Keiner gewählt: alle Tage. |
| **Staffeln bei arte** | MediathekView liefert arte-Serien ohne Staffel im Titel ("... - (1/8)" für jede Staffel). Das Plugin liest Staffel und Folge dann aus arte's Seitenadresse (`...-staffel-3-1-8/`), damit jede Staffel ihre eigene Datei bekommt (`S03E01`). |
| **arte mit eingebrannten Untertiteln** | Fassungen "... (mit Untertitel)" bzw. "... (Originalversion mit Untertitel)" werden übersprungen, wenn dieselbe Fassung ohne eingebrannte Untertitel ebenfalls in den Suchergebnissen steht. Automatisch, keine Einstellung. |
| **Nur Serien herunterladen** | Lädt nur Inhalte, bei denen Staffel und Episode (SxxExx) erkannt wurden (`EnforceSeriesParsing`). |
| **Absolute Nummerierung erlauben** | Erlaubt Episoden wie "Episode 5" statt "S01E05". (Nur aktiv wenn "Nur Serien" aktiv). |
| **Metadaten (.nfo) erstellen** | Generiert NFO-Dateien mit Beschreibungen und Tags für Jellyfin/Kodi. Enthält auch das Sendedatum (`<aired>`). |
| **Sprachfassungen** (Reiter *Download*) | Entscheidet, welche Sprachfassungen überhaupt gespeichert werden: *Alle Sprachen* (Standard) oder *Nur bestimmte Sprachen* mit einer Liste von ISO-Codes (`deu, eng`). Der Filter gilt auch für die Hauptspur - ist deren Sprache nicht dabei, wird die passende Fassung als Video geladen, und findet sich keine, wird die Sendung übersprungen. Ohne erkennbare Sprache gilt eine Hauptspur als Deutsch. |
| ↳ **Fehlende Tonspuren finden** | Erkennt weitere Sprachfassungen am URL-Muster (ARD) und baut ihre Tonspur synchron ins Video ein (siehe [Sprachfassungen synchron](#-sprachfassungen-synchron)). |
| ↳ **Verwandte Suchtreffer mit zusätzliche Tonspuren finden** | Führt eigenständige Suchtreffer derselben Folge (arte, ZDF/ZDFneo/3sat) als zusätzliche Tonspur zusammen - synchron ins Video eingebaut. |
| ↳ **Sprachfassungen nachträglich hinzufügen** | Baut eine später auftauchende Fassung als Tonspur synchron in die vorhandene Folge ein. Ist die Folge oder der Film nur in einer anderen Sprache da (z.B. `Titel.eng.mkv`) und taucht die deutsche Fassung auf, wird umgekehrt das deutsche Video geladen und ersetzt das alte; dessen Ton wird aus der Datei auf der Platte synchron eingebaut (ohne erneuten Download). Ist die alte Fassung anders geschnitten, bleibt sie als `Titel - Englisch.mkv` daneben. Setzt die erweiterte Duplikaterkennung voraus - fehlt sie, meldet sich ein Hinweisfenster und das Abo lässt sich nicht speichern. |
| ↳ **In der Mediathek nach Sprachfassungen vorhandener Videos suchen** | Sucht für die deutschen Videos des Abos bei MediathekViewWeb nach anderen Sprachfassungen - auch wenn die Suche des Abos sie nicht (mehr) liefert. Die Sendung wird wie beim Metadaten-Anbieter erkannt (Download-Verlauf, sonst die in der Datei eingebetteten Metadaten), dann wird nach demselben Titel in einer anderen Sprache gesucht (z.B. „Eternal (Englisch)“; gleiche Staffel/Folge bzw. Titel, Länge höchstens 10 % abweichend, keine Trailer, Audiodeskription oder Gebärdensprache). Gefunden werden nur Sprachen, die das Abo behält („Tonspur-Sprachen“). Die Fassung wird geladen, mit dem Video synchronisiert und eingebaut, anders geschnitten als eigene Version abgelegt. Jedes Video höchstens einmal pro Woche, pro Lauf höchstens 25. |
| ↳ **Wenn die OV-Sprache nicht bestimmbar ist** | Manche Sender nennen die Sprache nie (ARD/ONE meldet nur `ov`). Wahlweise: einen ISO-Code verwenden, als `und` speichern oder die Spur nicht speichern. |
| ↳ **Sprachcodes nachtragen** | Benennt vorhandene `*.und.mka` um und taggt sie neu, sobald die Sprache bekannt wird - auch wenn der Sender sie erst bei einer Neuausstrahlung nennt. |
| **Untertitel für Gehörlose und Schwerhörige** (Reiter *Barrierefreiheit*) | Lädt Untertitel mit Geräuschen und Musik als `Folge.deu.sdh.vtt` - erkannt bei arte, ARD (`closed-captions`) und ZDF (praktisch alle ZDF-Untertitel). Standardmäßig an; ausgeschaltet fehlen bei ZDF und oft bei arte die deutschen Untertitel ganz. Auch als Abo-Standardwert einstellbar. |
| **Audiodeskription / Klare Sprache** (Reiter *Barrierefreiheit*) | Zwei getrennte Schalter, beide standardmäßig aus; jeder klappt sein eigenes Untermenü mit den drei Erkennungs-Optionen auf (URL-Muster, verwandte Suchtreffer, nachträgliches Hinzufügen). So lässt sich die eine Fassung suchen, ohne die andere mitzunehmen. Sind beide aus, werden solche Fassungen übersprungen. |
| **Nur wenn diese Tonspur verfügbar ist** (Reiter *Suche*) | Lädt nur Titel, die eine Tonspur in einer der angegebenen Sprachen haben (mehrere mit Komma). |
| **Untertitel-Sprachen** (Reiter *Download*) | Welche Untertitel mit bekannter Sprache (arte, ARD, ZDF) geladen werden: *Nur Untertitel zu den Tonspuren* (Standard) oder *Zusätzlich diese Sprachen* mit einer Liste von ISO-Codes, z.B. `deu`, damit es zu jeder Originalversion auch deutsche Untertitel gibt - falls vorhanden. Auch als Abo-Standardwert einstellbar. arte-Fassungen mit eingebrannten Untertiteln ("mit Untertitel") werden übersprungen, wenn dieselbe Fassung ohne eingebrannte Untertitel ebenfalls angeboten wird. |
| **TTML-Untertitel weglassen, wenn es sie auch als WebVTT gibt** (Reiter *Download*) | Standardmäßig an. ZDF, ARD und KiKA bieten denselben Untertitel oft als TTML (`.ttml`) und WebVTT (`.vtt`) an; Jellyfin kann nur WebVTT anzeigen. Die WebVTT-Adresse wird vorher beim Sender geprüft - gibt es sie nicht, wird die TTML-Datei wie bisher geladen. |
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
| ↳ **Bessere Fassung ersetzt die alte auch, wenn alte Untertitel verloren gehen** | Standardmäßig aus. Ist die bessere Fassung anders lang, bleiben sonst beide Versionen, wenn alte Untertitel nicht neu geladen werden können. Ein alter Untertitel gilt als abgedeckt, wenn die neue Fassung einen in seiner Sprache mitbringt (`.deu.vtt` durch `.deu.sdh.vtt`; erzwungene nur durch erzwungene). Mit diesem Haken werden auch Untertitel ohne Sprachangabe (`Folge.srt`) oder in das Video eingebaute gelöscht und die alte Fassung ersetzt. Fehlt eine Tonspur-Sprache, bleiben weiterhin beide Versionen. |
| **Bevorzugte Reihenfolge** | Legt fest, welche Auflösung bevorzugt wird: *Höchste zuerst* (Standard) oder *Niedrigste zuerst* (spart Speicherplatz). |
| **Min. / Max. Auflösung** | Legt den zulässigen Auflösungsbereich fest (2160p/4K bis 144p). Streams außerhalb des Bereichs werden übersprungen. Für jeden Stream wird die reale Auflösung per ffmpeg ermittelt (verlangsamt den Scan leicht; prüft automatisch, ob die URL noch gültig ist). |
| ↳ **Streng** | Überspringt Streams, deren Auflösung nicht ermittelt werden konnte. Andernfalls wird eine Schätzung anhand der Ziel-Qualität (1080p/720p/480p) verwendet. (Nur aktiv wenn Min. oder Max. Auflösung gesetzt). |
| **Duplikate auch am Sendedatum erkennen** (Reiter *Download*, unter „Erweiterte Duplikaterkennung“) | Für Sendungen, deren Wiederholungen mit neuer Nummer oder neuem Titel zurückkommen (z.B. *Bares für Rares*). Das ursprüngliche Sendedatum kommt aus der Video-Adresse (ZDF: `241017_1505_…`) und aus dem Titel („… vom 17. Oktober 2024“); als Duplikat gilt eine Folge, wenn eines der beiden Daten schon im Ordner ist. Liegt schon eine Folge von diesem Tag im Ordner (`<aired>` in der `.nfo`, sonst ein Datum in Titel oder Dateiname), wird nichts geladen. Fehlt sie, wird die Wiederholung geladen – auch wenn eine andere Folge dieselbe Nummer trägt. Nur für Sendungen mit höchstens einer Folge pro Tag. |
| **Vorschaubild des Senders speichern** | Speichert das Vorschaubild der Sendung von ihrer Mediathek-Seite (ZDF, ARD, arte, 3sat …) als `<Videoname>-thumb.jpg` neben dem Video; Jellyfin zeigt es als Episodenbild. Gelesen wird, was die Seite für Link-Vorschauen angibt (`og:image`, ersatzweise `twitter:image` oder JSON-LD). Liegt schon ein `-thumb`-Bild neben dem Video, bleibt es unverändert. Der Standardwert unter *Abo-Standardwerte* gilt auch für manuelle Downloads. Tipp: damit Jellyfin das Bild nicht durch ein anderes ersetzt, in der Bibliothek bei *Episoden-Bildabrufer* Online-Quellen wie „TheMovieDb“ abwählen. |
| **Episodennummer dreistellig** | Dateinamen mit `S2026E005` statt `S2026E05`, für Sendungen mit mehr als 99 Folgen pro Staffel. |
| **Zusatz am Dateinamen** | Fester Text, der **nur an den Dateinamen** angehängt wird, nie an den NFO-Titel – z.B. ` - Die Trödel-Show mit Horst Lichter`, damit alle Dateinamen gleich enden. Endet der Titel schon mit dem Text, wird er nicht doppelt angehängt. |
| **Aus dem Titel entfernen** | Entfernt feste Textteile **nur aus dem Episodentitel in der .nfo** (den Jellyfin anzeigt), z.B. „Die Trödel-Show mit Horst Lichter“ bei *Bares für Rares*. Der Dateiname behält den Titel so, wie der Sender ihn liefert. Ein Eintrag pro Zeile; der Text wird samt Trennzeichen (` - `, ` \| `, `: `) entfernt. Gilt für neue Downloads. |
| **Datum/Uhrzeit im Titel** | Hängt das Datum oder die Uhrzeit an den Titel an (ideal für News/Daily). |
| **Episodennummer dreistellig** | Dateinamen mit `S2026E005` statt `S2026E05`, für Sendungen mit mehr als 99 Folgen pro Staffel. Standardmäßig aus. |
| **Aus dem Titel entfernen** | Entfernt feste Textteile **nur aus dem Episodentitel in der .nfo** (den Jellyfin anzeigt), z.B. „Die Trödel-Show mit Horst Lichter“ bei *Bares für Rares*. Der Dateiname behält den Titel so, wie der Sender ihn liefert. Ein Eintrag pro Zeile; der Text wird samt Trennzeichen (` - `, ` \| `, `: `) entfernt. |
| **Zusatz am Dateinamen** | Fester Text, der **nur an den Dateinamen** angehängt wird, nie an den NFO-Titel – z.B. ` - Die Trödel-Show mit Horst Lichter`, damit alle Dateinamen gleich enden. Endet der Titel schon mit dem Text, wird er nicht doppelt angehängt. |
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
* Liegen ein deutsches Video und eines in einer anderen Sprache nebeneinander (`Film.mkv` und `Film.eng.mkv` - Jellyfin zeigt zwei Versionen), wird der Ton des anderen synchron ins deutsche Video eingebaut, aus der Datei auf der Platte, und das andere Video danach entfernt. Ist es anders geschnitten, bleibt es als `Film - Englisch.mkv`. Eine `Film.eng.mka` gehört dabei immer zum deutschen Video, nicht zum englischen.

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

### 🏷️ Metadatenprovider
(Jellyfin: *Dashboard → Bibliotheken → Bibliothek verwalten*)

Das Plugin stellt **MediathekViewWeb** als Metadatenquelle für **Serien**, **Episoden** und **Filme** bereit. Damit erhalten Inhalte auch ohne lokale `.nfo`-Dateien Titel, Beschreibung, Sendedatum, Sender und Staffel-/Episodennummer – z. B. wenn TMDB & Co. eine Sendung nicht kennen.

**Aktivieren:** In den Einstellungen der Bibliothek unter *Metadaten-Downloader* den Eintrag **MediathekViewWeb** für den jeweiligen Typ (Serie, Episode, Film) anhaken. Standardmäßig steht er am Ende der Liste und füllt damit nur Felder, die andere Provider leer gelassen haben. Wird er nach oben geschoben, haben seine Daten Vorrang.

**So wird ein Eintrag gefunden** (Episoden & Filme, in dieser Reihenfolge):
1. **Download-Historie / ID:** Die MediathekView-ID aus der Download-Historie des Plugins (über den Dateipfad) oder aus der Provider-ID des Elements (z. B. aus einer NFO) wird über die MediathekViewWeb-API abgefragt.
2. **Eingebettete Metadaten:** Die beim Download in `.mkv`/`.strm` eingebetteten Metadaten werden gelesen – funktioniert auch, wenn ein Beitrag nicht mehr in der Mediathek verfügbar ist.
3. **Suche:** Für Dateien, die nicht über das Plugin geladen wurden, wird in MediathekViewWeb nach Thema (Serienname) und Titel gesucht und über Staffel/Episode bzw. Titelähnlichkeit abgeglichen. Die Suche entfällt, wenn ein anderer Provider das Element bereits erkannt hat (TMDB-, IMDb- oder TVDB-ID vorhanden).

**Serien** erhalten das Thema als Namen und den Sender als Studio. Das Thema wird zusätzlich als Provider-ID gespeichert und von den Episoden für die Suche verwendet.

**Weitere Funktionen:**
*   **Externe ID:** Die MediathekView-ID wird im Metadaten-Editor angezeigt und kann dort bearbeitet werden.
*   **Externer Link:** Elemente erhalten einen Link zur Sendungsseite in der Mediathek des Senders (bzw. eine MediathekViewWeb-Suche, falls keine Seite bekannt ist).
*   **Identifizieren:** Serien und Filme können über *Identifizieren* manuell einem MediathekViewWeb-Thema bzw. -Eintrag zugeordnet werden (Jellyfin bietet *Identifizieren* nicht für Episoden an).
*   **Filme:** Das Sendedatum wird bei Filmen nicht als Erscheinungsdatum/-jahr übernommen, da es nichts über das Produktionsjahr aussagt.
*   **Bilder:** MediathekViewWeb selbst liefert keine. Unter *Bild-Downloader* lässt sich aber **MediathekViewWeb** für Episoden und Filme anhaken: Die Sendung wird wie oben erkannt und das Vorschaubild von ihrer Seite beim Sender angeboten (dasselbe, das ein Download als `-thumb.jpg` ablegt) - als Episodenbild, bei Filmen als Vorschau- und Hintergrundbild. So bekommen auch ältere Folgen ohne `-thumb.jpg` und fremde Dateien das Senderbild. Ist die Sendungsseite nicht mehr erreichbar, gibt es kein Bild; Serien-Poster werden nicht geliefert.

### 💬 Untertitelprovider
(Jellyfin: *Dashboard → Bibliotheken → Bibliothek verwalten → Untertitel-Downloads*)

Das Plugin stellt **MediathekViewWeb** als **Untertitel-Downloader** für **Episoden** und **Filme** bereit. Damit lassen sich die Untertitel der Sender nachträglich über Jellyfin laden – automatisch (geplante Aufgabe *Fehlende Untertitel herunterladen*) oder manuell über *Untertitel bearbeiten → Suchen*.

**Aktivieren:** In den Einstellungen der Bibliothek unter *Untertitel-Downloader* den Eintrag **MediathekViewWeb** anhaken und als Sprache *Deutsch* auswählen.

**So werden Untertitel gefunden** (in dieser Reihenfolge):
1. **Download-Historie:** Die MediathekView-ID aus der Historie wird bei MediathekViewWeb nach den Untertiteln abgefragt.
2. **Eingebettete Metadaten:** Die in `.mkv`/`.strm` eingebettete Untertitel-URL wird direkt angeboten.
3. **ID aus den eingebetteten Metadaten:** wird bei MediathekViewWeb nach den Untertiteln abgefragt.
4. **Suche** in MediathekViewWeb nach Titel, Thema und Episodennummer – jeweils erst mit Thema, dann nur nach dem Titel (falls das Thema in der Mediathek anders heißt, z. B. „Hubert und Staller“ statt „Hubert ohne Staller“):
    1. mit Originaltitel und Original-Thema aus den eingebetteten Metadaten (falls vorhanden),
    2. mit dem Namen aus Jellyfin. Als Thema werden bei Episoden nacheinander das vom Metadatenprovider an der Serie gespeicherte Mediathek-Thema, der Serienname und der Name des Serienordners versucht.

   Diese Treffer werden als Teiltreffer angeboten und nicht genutzt, wenn in der Bibliothek eine perfekte Übereinstimmung verlangt wird – das ist in Jellyfin standardmäßig aktiv, die automatische Aufgabe nutzt Teiltreffer also nur, wenn die Option abgeschaltet wird.

   Treffer, deren Länge mehr als 30 Sekunden von der Datei abweicht (andere Schnittfassung, Hörfassung, Trailer), werden dabei nicht angeboten - ihre Untertitel liefen versetzt. Die übrigen kommen nach Nähe der Länge sortiert, der passendste zuerst.

**Hinweise:**
*   Die Untertitel-URL wird immer in die MediathekViewDL-Metadaten eingebettet, auch wenn *Untertitel herunterladen* deaktiviert ist (gilt für neue Downloads).
*   Es werden ausschließlich **WebVTT**-Untertitel (`.vtt`) geliefert und nicht konvertiert, da Jellyfin TTML nicht als externe Untertitel akzeptiert.
*   Die Mediathek bietet nur deutsche Untertitel an – für andere Sprachen gibt der Provider keine Ergebnisse zurück.
*   Für Elemente des virtuellen Kanals *Mediathek (Virtual)* greift der Untertitelprovider nicht.

---

## ❤️ Danksagung & Disclaimer

*   **Original:** Dieser Fork baut auf [CatNoir2006/jellyfin-plugin-MediathekViewDL](https://github.com/CatNoir2006/jellyfin-plugin-MediathekViewDL) auf – danke an CatNoir2006 für das Plugin und die Zusammenarbeit.
*   **Danke:** Ein großer Dank geht an das Team von [MediathekViewWeb.de](https://mediathekviewweb.de/) für die Bereitstellung der API, ohne die dieses Plugin nicht möglich wäre.
*   **Disclaimer:** Dieses Plugin dient der Automatisierung des Zugriffs auf öffentlich verfügbare Inhalte. Bitte beachten Sie die Nutzungsbedingungen der jeweiligen Sender und Mediatheken. Die Nutzung erfolgt auf eigene Gefahr.

---
## Letzte Anpassung der Readme
* Plugin: v0.0.0.76 (Fork)
