# Extensions du launcher

Ce dépôt contient les extensions officielles du launcher de serveurs, et le **catalogue** que le launcher affiche dans sa page 🧩 Extensions.

| Extension | Dossier | Ce qu'elle fait |
|---|---|---|
| 📱 Pont Bedrock ↔ Java | `Bedrock/` | Les joueurs Bedrock rejoignent un serveur Java (Geyser, Floodgate, ViaVersion) |
| 🩺 Analyse des crashs | `CrashAnalyzer/` | Explique pourquoi un serveur a planté et quoi faire |
| 🗺 Carte du monde | `WorldMap/` | Carte du monde dans le navigateur (squaremap 2D ou BlueMap 3D) |
| ☀ Thème clair, 🌊 Thème Océan | `Themes/` | Couleurs de l'interface |

## Publier

Dans PowerShell, depuis ce dossier :

```powershell
.\publier-extensions.ps1
```

Le script fabrique les fichiers `.lsx`, crée une *release* GitHub avec, et met à jour `catalogue.json`.
Il faut [GitHub CLI](https://cli.github.com) (`gh auth login` une fois) ; sinon il dit quoi faire à la main.

Le launcher lit le catalogue ici :
`https://raw.githubusercontent.com/<compte>/Launcher_Serveur_Extensions/main/catalogue.json`

## Ajouter l'extension de quelqu'un d'autre au catalogue

Ajoute une entrée dans `catalogue.json` (le script garde les entrées qu'il n'a pas fabriquées) :

```json
{
  "id": "son-extension", "name": "Son extension", "description": "…", "author": "Pseudo",
  "version": "1.2.0", "api": 1, "type": "code", "icon": "⭐",
  "repo": "https://github.com/pseudo/son-extension",
  "download": "https://github.com/pseudo/son-extension/releases/download/v1.2.0/son-extension.lsx",
  "sha256": "<empreinte du .lsx>", "official": false, "games": [ "Minecraft Java" ]
}
```

L'empreinte se calcule avec `Get-FileHash fichier.lsx -Algorithm SHA256`. Le launcher refuse un fichier dont l'empreinte ne correspond pas, et marque l'extension « vérifiée ». Ne mets dans le catalogue que des extensions dont tu as lu le code : une extension peut tout faire sur la machine.

Sans passer par le catalogue, n'importe qui peut installer une extension depuis le lien de son dépôt GitHub. Le launcher prévient alors qu'elle n'est pas vérifiée.

## Créer une extension

1. Copie le dossier `_Modele` (les dossiers qui commencent par `_` ne sont pas publiés), et renomme-le.
2. Dans `extension.json`, change l'`id` (minuscules et tirets), le nom et la description. Dans le `.csproj`, change `AssemblyName` et `RootNamespace`, puis le nom de la `.dll` dans `entry`.
3. `dotnet build -c Release` fabrique `bin/<id>.lsx`. Pour l'essayer : page Extensions → « Choisir le fichier… », ou `lsrv ext install bin/<id>.lsx`.

Une extension est une bibliothèque .NET 10 (C# et Razor) qui utilise uniquement le **SDK** (`Launcher_Serveur.Sdk`) :

- **`IExtension.Start(host)`** est appelé au chargement : c'est là que tout se branche.
- **Événements** : `host.BeforeStart` (juste avant le lancement d'un serveur), `host.Line` (chaque ligne de console), `host.Stopped` (arrêt ou plantage).
- **Serveurs** : `host.Servers`, `host.GetServer(nom)`. Pour chaque serveur : dossier, jeu, port, plugins/mods (`Addons` : installation depuis Modrinth), commandes, variables d'environnement au lancement, et données propres à l'extension (`GetData` / `SetData`).
- **Interface** : `host.Ui.Add(UiSlot.ServerTab | ServerAddress | ServerTop | Settings, typeof(MonComposant), titre, quand)`. Les composants reçoivent le paramètre `ServerName` et peuvent injecter `IExtensionUi` (messages, confirmations, copier, ouvrir un lien). Ils peuvent utiliser les styles du launcher : `card`, `btn primary`, `notice`, `help`, `dim`, `tunnel-card`…
- **Terminal (lsrv)** : `host.Commands.Add("nom", "usage", "description", ctx => …)`.
- **Alertes** : `host.Alert(serveur, clé, "warning", titre, message)` (cloche du launcher, et Discord si le bot est actif).

Les commandes sont courtes et en anglais (`bedrock`, `map`, `why`), les textes affichés en français.

Une extension faite pour une version du SDK (`"api": 1`) continue de marcher avec les versions suivantes du launcher.

## Thème

Un thème est juste un dossier dans `Themes/`, avec `extension.json` (`"type": "theme"`, `"entry": "theme.css"`) et un fichier CSS qui change les couleurs :

```css
:root { --bg: #0b1320; --panel: #132238; --text: #e4eefc; --accent: #0ea5e9; }
```

Les variables disponibles sont en haut du fichier `wwwroot/css/app.css` du launcher. Pour la sécurité, le launcher retire les `@import` et les images venues d'internet.
