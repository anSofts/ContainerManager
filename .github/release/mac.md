App nativa macOS (SwiftUI) per gestire container **Docker**, **Apple Container** e risorse **Kubernetes** tramite le CLI ufficiali.

## Installazione

1. Scarica `ContainerManager-…-macos-arm64.zip` e aprilo: si ottiene `ContainerManager.app`.
2. Spostala in **Applicazioni**.
3. Al primo avvio fai clic destro sull'app → **Apri** → **Apri**. L'app non è firmata con un Developer ID, quindi macOS chiede conferma una volta.

Requisiti: macOS 14 o successivo, Mac con Apple Silicon. Per i Mac Intel compila dai sorgenti con `native/build.sh`.

## Funzioni

- Elenco, avvio, arresto e riavvio dei container; repliche dei deployment Kubernetes.
- Configurazione e log in streaming con le righe sensibili mascherate.
- Creazione di container con le variabili passate tramite file privato, mai sulla riga di comando.
- Aggiunta di container da archivi di immagine o file system esportati (anche trascinandoli sulla finestra o sull'icona nel Dock).
- Modifica dei container Docker con snapshot, copia verificata e backup ripristinabile.

Dettagli in [native/README.md](https://github.com/anSofts/ContainerManager/blob/main/native/README.md).
