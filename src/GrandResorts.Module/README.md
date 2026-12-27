# Grand Resorts

Im MatGame-Host mit `MatGameGames=grandresorts` oder der Vorgabe `all` bauen.
Der Pfad lautet `/grandresorts/`. Die WebGL-Szene lädt keine externen Dateien.
Die Maus verschiebt die Ansicht, das Rad zoomt und die Pfeile drehen das Brett.

Der Server berechnet Würfe, Transaktionen und Endwertung. Private Räume verwenden Gastnamen und pro Sitz ein zufälliges Ticket im Sitzungsspeicher des Tabs. Es gibt keine Kontobindung, keine dauerhafte Rangliste und keine Datenbankmigration.
Ein Prozess hält bis zu 300 Räume. Nach zwei Stunden ohne Aktivität oder beim Neustart verfallen sie.
Ein Spiel benötigt einen einzelnen Host-Prozess, da die Räume im Arbeitsspeicher liegen.

Tests im Stammverzeichnis

    node --test tests/sdk/grandresorts.test.mjs
    dotnet test tests/MatGame.Tests -p:MatGameGames=grandresorts --filter ResortTests
