# Messung: schärfere Welt im maximierten Fenster

Stand: 30.12.2026. Dave hat die Messung am 30.12. auf der Karte „Messen“ freigegeben. Den Zeitpunkt nennt er noch, gemeinsam mit den anderen Punkten für L-KOLDBEUSING.

## Frage

Was kostet die Welt je Zeichenschritt mit der Pixelzahl von 1920x1080, 2560x1440 und der vollen Fenstergröße 5120x2054? Budget und Abbruchregel stehen in https://claude.ai/artifact/TXuVVeY5vQePZDeUsFwCuA.

## Zeit

6 Starts zu je etwa 55 s, zusammen 5 bis 6 min, mit Ruhezeit etwa 8 min. Zeitbudget im Skript: 480 s. Externer Bildschirm (5120x2160), Netzbetrieb.

## Vorbereiten (braucht den Vordergrund nicht)

1. WYU `3496c8e` in einen eigenen Ordner `S` auschecken und `wyu-messschalter.diff` anwenden (`git apply`).
2. Mit dem Paket 52796137520 bauen: `dotnet build src/WorldsYetUnseen.Client -c Release -p:RestoreLockedMode=true`.
3. Den Mess-Build der Engine in einen neuen, leeren Ordner laden: `gh run download 52824383700 -R DaveBeusing/Groundwork -n diag`. Der Lauf steht auf „failure“, siehe unten. `Get-FileHash` muss `632D0202E798AF9C741AC73B4C053D6CBADB3790ED717F9D0A6BE6CE93D2B0CA` ergeben. Damit `Groundwork.Rendering.D3D12.dll` in `S\artifacts\bin\WorldsYetUnseen.Client\release` ersetzen. Danach nicht mehr bauen, sonst kommt die alte Datei zurück.
4. `werkzeuge` neben `S` anlegen: `probe-bin` und `gpuzeit.ps1` vom letzten Termin, dazu `plan-schaerfe.ps1`.
5. `plan-schaerfe.ps1 -DryRun` muss sechsmal `exe=True` und `probe=True` melden.

## Messen

`plan-schaerfe.ps1`. Reihenfolge: heute, mittel, voll, voll, mittel, heute. Eingaben halten den Lauf an wie beim letzten Termin.

Das Skript prüft nach jedem Lauf selbst Bildgröße und Wolken und hält mit `STOPP` an, wenn etwas nicht stimmt.

## Was geprüft ist

- Auf einem Windows-Server von GitHub mit Software-Grafik: Zeiten je Zeichenschritt kommen an, die drei vorhandenen Tests der Wolkenschichten bestehen, und die Grenze lässt sich verschieben (mit 50000 Pixeln lehnt die Engine die Wolken ab).
- **Nicht geprüft:** ein Bild über 1920x1080. Der Server lässt nur Fenster bis etwa 1024x768 zu, deshalb ist der Test dafür fehlgeschlagen. Das zeigt sich erst im zweiten Lauf auf L-KOLDBEUSING.

## Danach

Alle Laufordner nach `schaerfere-welt/lauf` kopieren. Auswertung: `python3 auswertung.py lauf`.

Der Mess-Build kommt nie auf master. Der Engine-Stand ist Groundwork `955a0f03` mit den Schaltern aus Commit `8cffd44` auf dem Branch `claude/project-thread-clz6gz`.
