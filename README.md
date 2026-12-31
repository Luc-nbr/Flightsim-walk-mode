# WalkMode voor MSFS 2024

Loop in first person door je toestel. Klik op een clickspot om naar een ChasePlane-view te springen,
en ga met een sneltoets weer lopen.

WalkMode is een los programma dat naast de sim draait. Het past geen toestellen aan en zet niets in je Community-map.

> **Status: eerste versie, nog niet in de echte sim getest.** De logica en de complete keten zijn getest met een
> nagebootste MSFS en ChasePlane. Zie [Eerste test in de sim](#eerste-test-in-de-sim).

## Nodig

- MSFS 2024 met de Camera API (Sim Update 5 of nieuwer). MSFS 2020 heeft die API niet.
- ChasePlane voor MSFS 2024, gestart. Zonder ChasePlane kun je wel lopen, maar niet naar views springen.
- `SimConnect.dll` uit de MSFS 2024 SDK, versie 1.6.6 of nieuwer. De SDK installeer je via de Developer Mode van de
  sim. Staat hij in `C:\MSFS 2024 SDK`, dan vindt WalkMode de DLL zelf. Kies hem anders in het
  venster met **Bestand kiezen**; hij staat in `SimConnect SDK\lib`.

## Installeren

Download `WalkMode` bij de laatste geslaagde run onder **Actions**, pak hem uit en start `WalkMode.exe`.
Zelf bouwen kan met de .NET 8 SDK:

```
dotnet publish src/WalkMode.App -c Release -o dist
```

## Gebruik

| Toets | Doet |
| --- | --- |
| `Ctrl+Alt+W` | Lopen beginnen of stoppen |
| `W` `A` `S` `D` + muis | Lopen en rondkijken |
| `Shift` | Rennen |
| `Ctrl` | Hurken |
| `E` of linksklik | Clickspot gebruiken waar je naar kijkt |
| `Alt` vasthouden | Muis vrij |
| `Ctrl+Alt+E` | Toestel inrichten, en weer gaan lopen |

Het WalkMode-venster heeft vier tabbladen: **Meten** voor de eerste test, **Toestel** met een kaart van je looppaden en clickspots, **Lopen** met je
lichaamslengte, hurkhoogte, tempo, hoofdbeweging, beeldhoek en muis, en **Toetsen**. Sluit je het venster, dan blijft
WalkMode bij de klok staan. Rennen en hurken kunnen ook met één druk aan en uit. Klik je niet op een clickspot, dan gaat de
klik naar de sim, zodat je deuren en schakelaars kunt bedienen.

### Een toestel inrichten

Dit doe je één keer per toestel. De sim geeft add-ons geen informatie over wanden en vloeren, dus die leg je zelf vast.

1. Kies in ChasePlane een view, bijvoorbeeld de stoel van de gezagvoerder.
2. Druk op `Ctrl+Alt+E`. De camera blijft op die plek en je zweeft vrij rond.
3. Druk op `O`: hier komt een clickspot, gekoppeld aan die view. Klopt de koppeling niet, kies de view dan in het
   tabblad **Toestel**.
4. Zweef naar het gangpad en druk op `P` voor een vloerpunt. Ga naar de volgende bocht en druk weer op `P`. Tussen de
   punten ontstaat een looppad. Het blauwe pad hoort op de vloer te liggen; `PageUp` en `PageDown` verschuiven de
   hoogte.
5. `N` begint een nieuw pad. Leg bij een trap een punt onderaan en een punt bovenaan.
6. Druk op `Ctrl+Alt+E`. Je loopt nu op je eigen paden.

`Delete` verwijdert de clickspot waar je naar kijkt, en anders het laatste vloerpunt. In het tabblad **Toestel**
wis je ook losse clickspots en paden, en pas je de breedte van een pad aan. Zonder looppaden loop je vrij rond, ook door wanden.

Instellingen, toestelprofielen en het logboek staan in `%APPDATA%\WalkMode`. Een profiel (`profiles\<toestel>.json`)
kun je met anderen delen; alleen de koppeling met hun eigen ChasePlane-views moeten zij opnieuw kiezen.

## Eerste test in de sim

Open eerst het tabblad **Meten** en start de meting. Zet je toestel daarvoor stil op de grond, met de cockpit in beeld. In ongeveer twee
minuten beweegt WalkMode de camera, vraagt met tekst in beeld wat je ziet en wisselt met `Shift+C` naar de walkaround en terug. De meting legt
vast welke kant de assen van de camera op wijzen en wat er bij de walkaround gebeurt; beide staan niet in de SDK. Het verslag staat in
`meting.txt`, naast `walkmode.log`, en bevat ook de plek van je toestel. `Esc` stopt de meting en geeft de camera terug.

Deze punten hangen ook af van gedrag dat niet of niet volledig is gedocumenteerd:

1. **Startpositie.** Druk vanuit een ChasePlane-view op `Ctrl+Alt+E`. Het beeld mag niet verspringen. Doet het dat wel,
   dan staat in `walkmode.log` bij `Startpositie camera` wat de sim opgaf.
2. **Terug naar ChasePlane.** Na een clickspot moet de juiste view openen en ChasePlane weer werken.
3. **Beeldhoek.** Blijven de stippen van clickspots niet op hun plek als je rondkijkt, zet dan
   **Clickspots anders uitlijnen** aan.
4. **Klikken.** Controleer of je tijdens het lopen een deur of schakelaar in het midden van het beeld kunt aanklikken.
5. **Overlay.** Zie je geen stip in het midden, zet de sim dan in venster- of randloze modus. Let ook op je framerate met de overlay aan; uitzetten
   kan in het tabblad **Lopen**.

De Camera API is nog bèta; een sim-update kan WalkMode breken.

## Opbouw

- `src/WalkMode.Core`: lopen, looppaden, toetsen, clickspots en de ChasePlane-verbinding. Draait op elk systeem.
- `src/WalkMode.App`: Windows-programma met SimConnect, invoer, overlay en het instellingenvenster.
- `tests/WalkMode.Tests`: tests van de kern.

Het lettertype is [B612](https://github.com/polarsys/b612), gemaakt voor cockpitschermen van Airbus, onder de
[SIL Open Font License](src/WalkMode.App/Fonts/OFL.txt).

WalkMode is geen product van Microsoft, Asobo of Parallel 42.
