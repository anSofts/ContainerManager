Prima versione dell'app nativa GNOME (GTK4 + libadwaita) per gestire container **Docker**, **Podman** e risorse **Kubernetes** tramite le CLI ufficiali.

## Installazione

```sh
tar -xzf ContainerManager-0.1.0-linux-x64.tar.gz      # oppure -linux-arm64
cd ContainerManager-0.1.0-linux-x64
./install.sh                                          # per l'utente corrente, in ~/.local
```

Per tutti gli utenti: `sudo PREFIX=/usr/local ./install.sh`. Per rimuoverla: `./install.sh --uninstall`.

Requisiti: GTK 4.14+ e libadwaita 1.5+ (Ubuntu 24.04, Debian 13, Fedora 40 o successivi); .NET è incluso. Se manca libadwaita: `sudo apt install libadwaita-1-0` oppure `sudo dnf install libadwaita`.

## Funzioni

- Elenco, avvio, arresto e riavvio dei container; repliche dei deployment Kubernetes.
- Configurazione e log in streaming con le righe sensibili mascherate.
- Creazione di container con le variabili in un file temporaneo `0600`, mai sulla riga di comando.
- Aggiunta di container da archivi di immagine o file system esportati, anche trascinandoli sulla finestra o con «Apri con».
- Modifica dei container Docker con backup ripristinabile, tramite il socket Unix locale.
- Podman locale (rootless) senza configurazione, più le connessioni di `podman system connection`.

Dettagli in [linux/README.md](https://github.com/anSofts/ContainerManager/blob/main/linux/README.md).
