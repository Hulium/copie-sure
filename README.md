# Copie Sûre

Copie Sûre est un utilitaire portable pour Windows 11. Il détecte les écarts entre un dossier source et sa copie, y compris quand l’un des dossiers se trouve sur un téléphone connecté en USB.

## Utilisation

1. Téléchargez puis ouvrez [CopieSure-1.1.exe](dist/CopieSure-1.1.exe).
2. Sélectionnez le dossier source puis le dossier copié. **Parcourir…** accepte les dossiers Windows, les lecteurs USB montés et les partages réseau. Vous pouvez aussi coller un chemin Windows ou déposer un dossier Windows sur son champ. **USB…** ouvre le stockage des appareils portables reconnus par Windows.
3. Cliquez sur **Comparer les dossiers**. Les sous-dossiers sont inclus.
4. Consultez le tableau des écarts. Les en-têtes trient les résultats et le menu permet de filtrer par état. Sélectionnez une ou plusieurs lignes puis utilisez `Ctrl+C` pour copier leurs détails.

## Vérifier la sauvegarde d’un téléphone Android

1. Branchez le téléphone en USB et déverrouillez-le. Dans ses options USB, choisissez **Transfert de fichiers / Android Auto**.
2. Dans Copie Sûre, cliquez sur **USB…** à côté de **Dossier source**. Ouvrez le téléphone puis son stockage partagé. Sélectionnez le dossier sauvegardé, par exemple `DCIM`.
3. Sélectionnez le dossier correspondant dans la sauvegarde, par exemple le dossier `DCIM` copié sur le PC. Le rapprochement se fait par nom et chemin relatif.
4. Lancez la comparaison. L’outil lit directement le flux fourni par Windows, en lecture seule. La disponibilité des dossiers et des fichiers dépend de ce que l’appareil expose à Windows.

## Lire le résultat

| État | Signification |
|---|---|
| Identique | Le contenu a été lu intégralement des deux côtés et tous les octets correspondent. |
| Différent | La taille ou le contenu diffère, ou un fichier occupe la place d’un dossier. Si les tailles correspondent, l’outil indique le premier octet divergent, en comptant à partir de 1. |
| Manquant | Le fichier apparaît uniquement dans le dossier source. |
| En plus | Le fichier apparaît uniquement dans le dossier copié. |
| Non vérifié | L’accès ou la lecture a échoué, ou l’entrée est un point de réanalyse Windows tel qu’un lien, une jonction ou un fichier cloud à la demande. Pour un dossier, la ligne concerne toute sa branche. |

**Annuler** ou `Échap` arrête la comparaison à la prochaine interruption possible de la lecture et conserve les résultats partiels.

La comparaison octet par octet couvre toutes les métadonnées contenues dans le fichier, notamment EXIF, IPTC et XMP, ainsi que l’image elle-même. Pour un fichier différent, la conservation de ses métadonnées intégrées reste indéterminée.

Le contrôle des dates de création et de modification est activé au départ. Les dates divergentes et les dates indisponibles ont des filtres distincts. Sélectionnez un résultat pour afficher les deux dates. Les dates USB sont comparées à la seconde. Lorsqu’une date USB arrive sans fuseau, elle est interprétée comme une heure locale du PC. Une date indisponible signifie que la propriété n’a pas pu être comparée. Les photos peuvent rester intactes quand seule une date du système de fichiers a changé.

Les dossiers vides, autorisations et flux NTFS alternatifs sont hors périmètre. Android ne présente via MTP que les emplacements accessibles au PC. Gardez le téléphone connecté et déverrouillé pendant l’analyse et fermez les applications susceptibles de modifier les deux dossiers.

## Compiler

Le projet utilise C#, WPF, le compilateur de .NET Framework fourni avec Windows et des API système. Il n’a aucune dépendance externe. Depuis un terminal PowerShell ouvert dans le dossier extrait, compilez avec cette commande.

```powershell
.\build.ps1
```

L’exécutable est généré dans `bin\CopieSure.exe`. Vous pouvez choisir un autre emplacement avec `-OutputPath`.

## Vérifier

Ces commandes compilent et lancent le banc de tests. Il crée ses fichiers dans un nouveau dossier temporaire et lit 512 Mio lors du contrôle de débit local. Les tests simulent les flux USB pour vérifier les lectures partielles, les dates indisponibles et les différences de contenu. Ils vérifient également les appels Windows utilisés par le sélecteur. La partie WPF vérifie les filtres et rend des captures de la fenêtre et du sélecteur USB.

```powershell
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('CopieSure-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
$testExe = Join-Path $fixture 'Verification.exe'
.\build.ps1 -Tests -OutputPath $testExe
& $testExe $fixture
```

## Organisation des sources

- `ComparisonEngine.cs` parcourt et rapproche les deux arborescences, puis classe les écarts.
- `FileTree.cs` définit l’accès aux arborescences et la lecture des dossiers Windows. `FileDates.cs` compare les dates disponibles.
- `PortableTree.cs` lit les dossiers et les flux exposés par Windows Portable Devices. `PortableInterop.cs` contient les interfaces natives utilisées.
- `WindowsFiles.cs` résout les chemins et compare les blocs à l’aide du runtime natif Windows.
- `FolderPicker.cs` affiche le sélecteur de dossiers Windows. `PortablePicker.cs` et `PortablePicker.xaml` gèrent le sélecteur USB.
- `MainWindow.xaml` et `MainWindow.cs` définissent l’interface et lancent le moteur en arrière-plan.

Le moteur ouvre les fichiers en lecture seule. Il élimine les tailles différentes avant la lecture et réutilise deux blocs de 1 Mio pour chaque analyse. Il s’arrête au premier écart de contenu. Le parcours et la lecture s’exécutent en arrière-plan et le tableau virtualise les lignes de résultats.
