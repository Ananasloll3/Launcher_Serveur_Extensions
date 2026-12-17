# Extensions du launcher

Ce dépôt contient les extensions officielles du launcher de serveurs, et le **catalogue** que le launcher affiche dans sa page 🧩 Extensions.

| Extension | Dossier | Ce qu'elle fait |
|---|---|---|
| 📱 Pont Bedrock ↔ Java | `Bedrock/` | Les joueurs Bedrock rejoignent un serveur Java (Geyser, Floodgate, ViaVersion) |
| 🩺 Analyse des crashs | `CrashAnalyzer/` | Explique pourquoi un serveur a planté et quoi faire, et repère les erreurs connues en direct (tous les jeux) |
| 🧩 Mods Valheim, V Rising et Rust | `GameMods/` | Mods BepInEx (Thunderstore) et plugins Oxide (uMod) : recherche, installation, mises à jour |
| 🗺 Carte du monde | `WorldMap/` | Carte du monde dans le navigateur (squaremap 2D ou BlueMap 3D), carte 7 Days to Die, RustMaps |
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
  "version": "1.2.0", "api": 2, "type": "code", "icon": "⭐",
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

Une extension est une bibliothèque .NET 10 (C#) qui utilise uniquement le **SDK** (`Launcher_Serveur.Sdk`). Depuis l'API 2, **chaque extension tourne dans son propre processus** : si elle plante ou se bloque, le launcher et les serveurs continuent, et le launcher la relance (3 fois au plus en 5 minutes, ensuite elle reste arrêtée avec un bouton « Relancer »).

- **`IExtension.Start(host)`** est appelé au démarrage de l'extension : c'est là que tout se branche.
- **Événements** : `host.BeforeStart` (juste avant le lancement d'un serveur), `host.Line` (chaque ligne de console), `host.Stopped` (arrêt ou plantage).
- **Serveurs** : `host.Servers`, `host.GetServer(nom)`. Pour chaque serveur : dossier, jeu, port, plugins/mods (`Addons` : installation depuis Modrinth), commandes, variables d'environnement au lancement, et données propres à l'extension (`GetData` / `SetData`).
- **Interface** : l'extension **décrit** ce qu'elle affiche, le launcher le dessine avec son propre style (dans la fenêtre comme dans l'interface web) :

  ```csharp
  host.Ui.AddView(UiSlot.ServerTab, "Mon onglet", ctx =>
  {
      var v = new View();
      v.Card("Mon onglet", c =>
      {
          c.Text("Port : " + ctx.Server.Port, TextStyle.Help);
          c.Button("Envoyer « say Bonjour »", async a =>
          {
              await a.Server.SendCommandAsync("say Bonjour");
              a.Success("Envoyé.");
          }, ButtonStyle.Primary);
      });
      return v;
  }, ViewFilter.MinecraftJava);
  ```

  Endroits : `ServerTab` (onglet), `ServerAddress` (fenêtre 🔗 Adresse), `ServerTop` (bandeau en haut d'un serveur), `Settings` (Paramètres).
  Éléments : `Card`, `Box`, `Header`, `Row`, `Stack`, `Title`, `Text`, `Notice`, `Badge`, `List`, `Code`, `CopyRow`, `Link`, `Progress`, `Log`, `Button`, `Toggle`, `Input`, `Choice`. Dans les textes, `**gras**`.
  La vue est recalculée à chaque affichage et après chaque action. Dans une action : `a.Value("id")`, `a.IsChecked("id")`, `a.Number("id")` pour lire les champs, `a.Success` / `a.Error` (bulle), `a.ConfirmAsync`, `a.Log` (journal en direct, pour les installations), `a.Copy`, `a.OpenUrl`. Pour redessiner depuis ailleurs (après un événement) : `host.Ui.Refresh(nomDuServeur)`.
- **Terminal (lsrv)** : `host.Commands.Add("nom", "usage", "description", ctx => …)`.
- **Alertes** : `host.Alert(serveur, clé, "warning", titre, message)` (cloche du launcher, et Discord si le bot est actif).

### Permissions

Dans `extension.json`, `"api": 2` et la liste de ce que l'extension doit pouvoir faire avec les serveurs. Le launcher la montre avant l'installation et refuse ce qui n'est pas demandé :

| Permission | Pour |
|---|---|
| `console` | lire la console (`RecentLines`, événement `Line`) et envoyer des commandes |
| `launch` | l'événement `BeforeStart` et les variables d'environnement au lancement |
| `addons` | installer, mettre à jour, activer ou désactiver des plugins et mods |
| `control` | redémarrer les serveurs |

Lire les infos d'un serveur, ses données d'extension, les alertes et l'interface ne demandent rien.
Les permissions limitent ce que l'extension fait **dans le launcher** ; comme tout programme, elle peut toujours lire tes fichiers et aller sur internet. D'où l'importance du catalogue vérifié.

Les commandes sont courtes et en anglais (`bedrock`, `map`, `why`), les textes affichés en français.

Les extensions de l'API 1 (avec des composants Razor) marchent encore, mais dans le launcher lui-même, sans cette protection : la page Extensions l'indique.

## Thème

Un thème est juste un dossier dans `Themes/`, avec `extension.json` (`"type": "theme"`, `"entry": "theme.css"`) et un fichier CSS qui change les couleurs :

```css
:root { --bg: #0b1320; --panel: #132238; --text: #e4eefc; --accent: #0ea5e9; }
```

Les variables disponibles sont en haut du fichier `wwwroot/css/app.css` du launcher. Pour la sécurité, le launcher retire les `@import` et les images venues d'internet.
