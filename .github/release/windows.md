Prima versione dell'app nativa Windows (WPF, tema Fluent di Windows 11) per gestire container **Docker**, **Podman** e risorse **Kubernetes** tramite le CLI ufficiali.

## Installazione

Scarica l'eseguibile per il tuo PC e avvialo: non richiede installazione né diritti di amministratore, e include .NET.

- `ContainerManager-…-windows-x64.exe` per i PC Intel e AMD
- `ContainerManager-…-windows-arm64.exe` per i PC ARM (es. Snapdragon)

L'eseguibile non è firmato: al primo avvio Windows SmartScreen può mostrare un avviso, da superare con **Ulteriori informazioni** → **Esegui comunque**.

Requisiti: Windows 10 1809 o successivo, oppure Windows 11; Docker Desktop, Podman o kubectl installati.

## Funzioni

- Elenco, avvio, arresto e riavvio dei container; repliche dei deployment Kubernetes.
- Configurazione e log in streaming con le righe sensibili mascherate.
- Creazione di container con le variabili in un file temporaneo con ACL riservata all'utente corrente.
- Aggiunta di container da archivi di immagine o file system esportati, anche trascinandoli sulla finestra.
- Modifica dei container Docker con backup ripristinabile, tramite la named pipe locale di Docker Desktop.

Dettagli in [windows/README.md](https://github.com/anSofts/ContainerManager/blob/main/windows/README.md).
