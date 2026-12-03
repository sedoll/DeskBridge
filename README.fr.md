<img src="docs/icon.png" width="96" alt="">

# DeskBridge

[한국어](README.md) | [English](README.en.md) | [简体中文](README.zh.md) | [日本語](README.ja.md) | [Español](README.es.md) | **Français**

Utilisez jusqu'à 4 PC avec une seule souris et un seul clavier (comme Mouse Without Borders ou Synergy).
Poussez la souris au-delà du bord de l'écran et elle passe sur le PC placé à côté.

- Jusqu'à 4 PC, Windows et Linux (X11) mélangés
- Partage de la souris et du clavier (y compris les touches coréennes Han/Eng et Hanja)
- Partage du presse-papiers (texte ; images aussi entre PC Windows)
- Glisser-déposer de fichiers (entre PC Windows) : faites glisser des fichiers dans l'Explorateur jusqu'à l'écran d'un autre PC et déposez-les dans n'importe quel dossier pour les copier. Pendant que vous transportez des fichiers vers un autre PC, une étiquette avec l'icône et le nom du fichier (par ex. `report.pdf 외 2개`, « et 2 autres ») suit le curseur
- Disposition des écrans : l'écran de chaque PC est dessiné à l'échelle selon sa résolution ; faites-les glisser pour qu'ils se touchent sur n'importe quel côté (haut, bas, gauche, droite). La disposition est partagée par tous les PC
- Dès qu'un PC est relié aux autres, les autres PC se relient entre eux automatiquement (chaque PC est directement relié à tous les autres)
- Le premier appairage trouve les PC du réseau local automatiquement ; ensuite, il se reconnecte tout seul avec les adresses mémorisées, même après un changement de réseau
- Tout le trafic est chiffré et authentifié avec une clé dérivée du mot de passe (AES-GCM, clés par session)

L'interface de l'application est en coréen. Ci-dessous, les noms des menus et boutons sont en français, avec le libellé coréen entre parenthèses.

## Téléchargement

Récupérez-le dans [Releases](../../releases).

- Windows : `DeskBridge.exe` (sans installation, .NET inclus)
- Linux x64 : `deskbridge`

## Utilisation

### Windows
1. Lancez `DeskBridge.exe` sur chaque PC. Quand il demande l'autorisation du pare-feu, choisissez **Oui** (예).
2. Saisissez le **même mot de passe** (8 caractères ou plus) sur chaque PC (비밀번호).
3. Sur un PC, cliquez sur **Rechercher sur ce réseau** (같은 네트워크에서 찾기), cochez les PC à ajouter et enregistrez (저장). Ces PC se relient aussi entre eux automatiquement.
4. Dans la disposition des écrans, faites glisser chaque écran pour qu'il corresponde à l'emplacement réel de vos moniteurs. Une modification faite sur un PC s'applique à tous.

Pour retirer un PC, sélectionnez-le dans la liste **PC connectés** (연결된 PC) des paramètres et cliquez sur **Déconnecter** (연결 해제).

Menu de l'icône de la zone de notification : **Déconnecter / Reconnecter** (연결 끊기 / 다시 연결), Paramètres (설정), Fenêtre de débogage (디버그 창), Quitter (종료).
Appuyez sur **Pause** pour ramener immédiatement la souris sur votre propre PC.
Relancer `DeskBridge.exe` n'ouvre pas une deuxième copie : cela ouvre les paramètres de celle qui tourne déjà.

### Linux (session Xorg)
```bash
sudo apt install libxtst6 xclip      # à adapter à votre distribution
chmod +x deskbridge
./deskbridge setup                   # mot de passe, ajout/retrait de PC, position de l'écran
./deskbridge
```
Les sessions Wayland ne sont pas prises en charge (choisissez une session « Xorg » sur l'écran de connexion).
Le glisser-déposer de fichiers et le presse-papiers d'images ne sont pas disponibles sous Linux.
Si le pare-feu ufw est actif, ouvrez le port : `sudo ufw allow 24850`.

## Utilisation entre réseaux différents

DeskBridge relie les PC directement, sans serveur relais. Quand les PC sont sur des réseaux différents, ils doivent pouvoir se joindre par l'un de ces moyens :

- Un VPN comme [Tailscale](https://tailscale.com) (le plus simple ; ses adresses sont mémorisées automatiquement après la première connexion)
- IPv6
- Une redirection de port sur le routeur (TCP 24850)

Vous pouvez aussi mettre une IP Tailscale ou un nom de domaine dans **Adresse d'un PC sur un autre réseau** (다른 네트워크의 PC 주소) dans les paramètres.

## Ports

- TCP 24850 : connexions
- UDP 24850 : recherche des PC sur le réseau local

## Dépannage

- **Les PC n'apparaissent pas lors de la recherche** : vérifiez que tous les PC ont la dernière version et sont autorisés dans le pare-feu. Passez le profil réseau en « Privé », ou désactivez l'isolation AP (isolation sans fil) du routeur.
- **Le curseur est invisible sur l'autre PC** : Windows masque le curseur sur les PC sans souris branchée. Pendant qu'un PC est contrôlé, DeskBridge active les « Touches souris » de Windows pour forcer l'affichage du curseur, puis restaure le réglage. Pendant ce temps, le pavé numérique peut déplacer la souris.
- **Un avertissement de sécurité s'affiche à chaque lancement** : les exe téléchargés sur internet portent une marque « provient d'internet ». DeskBridge retire cette marque de son propre exe au premier lancement, donc l'avertissement ne revient plus ensuite. Seul un exe signé numériquement évite l'avertissement du tout premier lancement.

## Mode débogage

- Windows : utilisez **Fenêtre de débogage** (디버그 창) dans le menu de la zone de notification, ou lancez `DeskBridge-debug.bat` (= `DeskBridge.exe --debug`).
  Elle affiche l'état en direct de ce PC (mode, position du curseur, connexions, disposition des écrans) et le journal au fur et à mesure. Activez **Enregistrer chaque mouvement de souris** (모든 마우스 이동 기록) pour noter chaque mouvement.
- Linux : `./deskbridge --debug` affiche la même chose dans le terminal.
- Emplacement des paramètres et du journal : Windows `%APPDATA%\DeskBridge\`, Linux `~/.config/DeskBridge/` (`deskbridge.json`, `deskbridge.log`)

## Problèmes corrigés et leurs causes

De vrais problèmes rencontrés pendant le développement. Consultez-les si vous voyez un symptôme semblable.

| Version | Symptôme | Cause | Correctif |
|---|---|---|---|
| v0.2 | Les PC sur le même routeur n'apparaissent pas lors de la recherche | Au premier lancement le mot de passe est vide, donc la fenêtre des paramètres s'ouvre d'abord, et tant qu'elle restait ouverte l'application ne répondait pas aux recherches. Avec cette fenêtre ouverte sur les deux PC, aucun ne trouvait l'autre. Le réseau était aussi en « Public », donc le pare-feu bloquait | Répondre aux recherches même quand les paramètres sont ouverts. Proposer au premier lancement d'ajouter une règle de pare-feu |
| v0.2 | Après une recherche, les PC ne sont plus jamais trouvés | Quand le côté qui cherche se ferme en premier, Windows renvoie une erreur (ConnectionReset) au côté qui répond, et cette erreur arrêtait le fil de réponse | Ignorer cette erreur et continuer à répondre |
| v0.2 | Le clavier fonctionne mais le curseur est invisible sur l'autre PC | Windows masque le curseur sur les PC sans souris branchée (par ex. les portables) | Activer les « Touches souris » de Windows uniquement pendant le contrôle pour forcer l'affichage du curseur, puis les restaurer |
| v0.3.2 | Le même PC apparaît deux fois dans la disposition et les connexions se refont sans arrêt | Les paramètres étaient enregistrés à côté de l'exe, donc lancer l'exe depuis un autre dossier l'enregistrait comme un nouveau PC. L'autre PC se souvenait des anciennes entrées et continuait à s'y connecter | Enregistrer les paramètres dans `%APPDATA%\DeskBridge\` et supprimer automatiquement les anciennes entrées portant le même nom de machine |
| v0.3.3 | Le curseur sur l'autre PC file vers un coin de l'écran et s'y bloque | Quand le curseur atteint le bord, l'application le cache au centre de l'écran, mais le mouvement qui avait touché le bord était laissé passer et renvoyait le curseur au bord. Dès lors, chaque mouvement comptait comme un saut du centre au bord (environ 960 px). Le journal de débogage le montrait comme des sauts d'environ 1000 px par mouvement | Bloquer le mouvement qui franchit le bord et mesurer le déplacement à partir de la position réelle du curseur |
| v0.3.4 | Sur le PC contrôlé (portable), ouvrir les paramètres de DeskBridge puis cliquer sur leur bouton de fermeture (X) fige la souris sur place | Un clic sur le bouton de fermeture d'une fenêtre fait tourner par Windows, dans le programme de cette fenêtre, une boucle « attendre le relâchement du bouton » qui ne traite que les messages de souris. DeskBridge injectait la souris reçue par ce même fil d'interface, donc le relâchement qui aurait terminé la boucle ne pouvait jamais être injecté (interblocage). Les boutons de fermeture des autres programmes fonctionnaient, car leur boucle tourne dans leur propre fil | Injecter la souris et le clavier reçus directement depuis le fil réseau, sans passer par le fil d'interface |
| v0.3.6 | En faisant vite des allers-retours entre PC avec des fichiers, ceux-ci se perdent parfois | Franchir un bord demande un instant pour vérifier ce qui est en train d'être glissé. (1) Relâcher le bouton pendant cette vérification envoyait le relâchement au mauvais PC : les fichiers étaient pris mais jamais déposés. (2) Filer vers le bord juste après avoir saisi un fichier terminait la vérification de 0,45 s avant que l'Explorateur ait commencé son glisser | Retenir un relâchement fait pendant la vérification et le rejouer comme un dépôt sur le PC où arrive le curseur. Attendre jusqu'à 0,9 s. Effacer l'état « fichiers en main » dès qu'ils sont déposés sur un autre PC |
| v0.3.8 | Après une connexion NoMachine à un PC Linux, la résolution affichée dans la disposition est plus petite que la vraie | La résolution n'était lue qu'une fois au démarrage, et NoMachine la modifie temporairement lors de la connexion | Linux vérifie la résolution chaque seconde, Windows à chaque changement des paramètres d'affichage ; si elle change, les PC connectés sont prévenus |

## Limitations

- Les boutons latéraux de la souris (précédent/suivant), Ctrl+Alt+Suppr et la saisie dans les fenêtres élevées (administrateur) ne sont pas transmis.
- Les fichiers déposés ailleurs que dans l'Explorateur ou sur le bureau sont enregistrés sur le bureau. Avec plusieurs onglets dans une fenêtre de l'Explorateur de Windows 11, les fichiers peuvent aller dans le dossier du premier onglet.
- 4 PC au maximum. Un PC avec plusieurs moniteurs est traité comme un seul grand écran.
- Pour démarrer avec Windows : appuyez sur `Win+R` → `shell:startup` et placez-y un raccourci vers l'exe.

## Compilation

Nécessite le SDK .NET 9.

```bash
dotnet publish DeskBridge -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
dotnet publish DeskBridge.Linux -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
DeskBridge.exe --selftest            # auto-test (selftest.log)
```

## Licence

MIT
