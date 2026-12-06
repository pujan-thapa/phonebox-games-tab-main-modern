# PhoneBox Games Tab

[English](README.md) · **Português (Brasil)**

Uma página **Games** para o [PhoneBox](https://github.com/ersinkoc/phonebox): enquanto você joga no PC com Windows, o
celular na mesa mostra o FPS ao vivo, o tempo de quadro, 1% / 0,1% low, um gráfico de FPS de 2 minutos, a capa do jogo,
o cronômetro da sessão, o tempo jogado hoje e o uso de GPU / CPU / RAM. Quando você não está jogando, mostra as sessões
recentes e os jogos mais jogados da semana.

![Aba Games durante o jogo](docs/screenshot-pt.png)

> Complemento da comunidade. Não faz parte do PhoneBox e não tem ligação com o autor dele. Usa só a API local pública
> do PhoneBox (`/api/push`, `/api/settings`) e o widget **Custom HTML**, então o app e o agente do PhoneBox não mudam.

## Recursos

- **FPS pelo RTSS.** A taxa por processo e o tempo de quadro são lidos da memória compartilhada do RivaTuner
  Statistics Server. O coletor não injeta código nos jogos; o RTSS precisa estar rodando e reconhecendo o jogo.
- **Escolha a telemetria de hardware.** Selecione MSI Afterburner ou o LibreHardwareMonitor incluído no coletor.
  A escolha fica salva localmente. O RTSS continua sendo a fonte de detecção do jogo e FPS por processo.
- **Sabe o que você está jogando.** Steam (nome, capa, horas totais na Steam), Xbox / Game Pass (nome e arte oficiais
  do catálogo da Microsoft Store), Epic, GOG e jogos `.exe` soltos.
- **Tempo de jogo.** Cronômetro da sessão, total de hoje, mais jogados dos últimos 7 dias, sessões recentes com o FPS médio.
- **Abre sozinha.** Uma regra do PhoneBox leva o celular para a aba Games quando um jogo abre e volta quando ele fecha.
- **Suas listas.** Arquivos de texto para incluir ou ignorar programas e para adicionar suas pastas de jogos.
- **Português e inglês**, seguindo o idioma do celular.

## Início rápido

### Antes de instalar

- Um PC com Windows 10/11 e [PhoneBox](https://github.com/ersinkoc/phonebox) 0.9.24 ou mais novo. Deixe o agente do
  PhoneBox em execução; o instalador detecta a porta automaticamente (padrão `8765`).
- **RTSS é obrigatório para detectar jogos e fornecer FPS**, independentemente da fonte de hardware escolhida.
  Instale e inicie o RivaTuner Statistics Server. No RTSS, confira se o perfil do jogo está com **Application
  detection level** diferente de **None/Off**. Se não houver um perfil para o jogo, adicione o arquivo `.exe`.
- Para compilar o coletor a partir desta pasta, instale o **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**.
  Se você já tiver uma pasta `bin\` pré-compilada, o **.NET 10 Desktop Runtime** basta, a menos que o instalador
  precise recompilar.
- Os dados de hardware são opcionais: escolha **MSI Afterburner** ou o **LibreHardwareMonitor** incluído. Não é
  necessário instalar o aplicativo do LHM para usar a biblioteca incluída.

### Instalar e abrir a página Games

1. Baixe e extraia este repositório (ou faça o clone).
2. Abra o PowerShell na pasta extraída do projeto — a pasta que contém `install.ps1` — com a mesma conta do Windows
   usada pelo PhoneBox e execute como Administrador. Autorize o aviso do UAC.
3. Execute:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

   A liberação da política vale somente para esse processo do PowerShell; ela não altera permanentemente a política
   do sistema. Se necessário, o instalador compila o coletor em `bin\`; também faz backup das configurações do PhoneBox em
   `%LOCALAPPDATA%\PhoneBoxGamesTab\`, adiciona a página **Games** e a regra automática **Game running → Games tab**,
   e cria a tarefa agendada **PhoneBox Games Tab** com o nível de execução mais alto para permitir que o
   LibreHardwareMonitor acesse os sensores de hardware. A tarefa inicia o coletor agora e no próximo logon, e o reinicia
   se ele fechar inesperadamente.
4. Atualize ou reabra o PhoneBox e abra a página **Games**. Inicie um jogo; a página deve mostrar o status e o FPS.
5. Em **Hardware telemetry**, selecione **MSI Afterburner** ou **LibreHardwareMonitor**. A escolha fica salva no
   navegador e dispositivo atuais; selecione-a também nos outros celulares ou navegadores que usar.

Normalmente, o instalador detecta a porta do agente do PhoneBox. Para uma porta personalizada, use
`.\install.ps1 -Port 9000`. Use `.\install.ps1 -NoRule` para não trocar de página automaticamente ou
`.\install.ps1 -Rebuild` para forçar a recompilação do coletor.

### Configurar as fontes de telemetria

| Dados | O que precisa estar em execução ou configurado |
|---|---|
| Detecção do jogo e FPS por jogo | RTSS, com a detecção de aplicativos ativada para o jogo. É sempre obrigatório; o seletor de hardware não altera isso. |
| Dados de hardware do MSI Afterburner | Inicie o MSI Afterburner e selecione-o no widget. Ative os sensores desejados em **Settings → Monitoring**. O mapeamento reconhece temperaturas de memória/junction da GPU e DIMM, além de `Composite Temperature` e `Temperature #1` do SSD quando o Afterburner as disponibiliza. O widget identifica as duas últimas como **SSD composite** e **SSD #1**. Os sensores e os valores baixos de FPS dependem do que o Afterburner reporta. |
| Dados de hardware do LibreHardwareMonitor | Selecione-o no widget. A biblioteca já vem no coletor, então não precisa instalar o aplicativo LHM separadamente. Os sensores disponíveis dependem do hardware, dos drivers e das permissões. |

A fonte selecionada é usada como está: se estiver offline ou não fornecer determinado sensor, o valor continua
indisponível (`—`); não há troca automática e silenciosa para outra fonte. Os dados de jogo/FPS do RTSS continuam
independentes. FPS médio e 1% / 0,1% low aparecem quando as respectivas fontes os reportam; os valores low vêm do
Afterburner quando disponíveis.
O widget começa usando MSI Afterburner; se você não o estiver executando, selecione LibreHardwareMonitor manualmente.

Os nomes dos sensores e identificadores das fontes são mapeados em `collector\telemetry-mappings.json`. Adicione ou
edite uma regra nesse arquivo para reconhecer outro rótulo; o coletor copia o arquivo para
`bin\telemetry-mappings.json` ao ser publicado. As regras do Afterburner podem corresponder a IDs de origem, nomes de
sensores e unidades; as regras do LHM podem corresponder ao tipo/ID do hardware, tipo do sensor e nomes.
`scale`, `aggregation` e os campos de exclusão tratam conversões de unidade e sensores de limite. Reinicie o coletor
depois de editar o arquivo copiado. O layout da memória compartilhada de FPS/tempo de quadro do RTSS também fica nesse
arquivo; o RTSS fornece dados de desempenho do jogo, não temperaturas de hardware.

### Confirmar se está funcionando

Com o RTSS em execução, abra o PowerShell na pasta do projeto e execute:

```powershell
dotnet .\bin\PhoneBoxGamesTab.dll --test
```

Durante cinco segundos, o comando lista os processos para os quais o RTSS reporta FPS e mostra os dados dos dois
leitores de hardware, incluindo a linha `Afterburner drives` com as temperaturas SSD composite e SSD #1 quando
disponíveis. Se esses valores estiverem indisponíveis, confirme se o Afterburner disponibiliza os sensores em
**Settings → Monitoring** e confira as regras correspondentes em `collector\telemetry-mappings.json`. Se o jogo não
aparecer nessa lista, confira o perfil do jogo no RTSS. Se aparecer aqui, mas não na página Games, confira as regras de
detecção abaixo e o log do coletor em `%LOCALAPPDATA%\PhoneBoxGamesTab\collector.log`.

Para remover a integração, execute `.\install.ps1 -Uninstall`. Isso remove a tarefa agendada, a página Games e a regra,
mas mantém os arquivos do coletor, o histórico de jogo e os backups das configurações. O histórico e os backups ficam
em `%LOCALAPPDATA%\PhoneBoxGamesTab\`.

## O que conta como jogo

A cada segundo o coletor olha a janela em primeiro plano. Esse programa vira o jogo quando desenha pelo menos
5 quadros por segundo e a primeira regra que se aplica diz sim:

1. `ignore.txt` (ou `ignorar.txt`): nunca é jogo, a menos que o mesmo executável também esteja no `include.txt`.
2. `include.txt` (ou `incluir.txt`): sempre é jogo (tem prioridade sobre `ignore.txt`).
3. Apps da Microsoft Store / Xbox: só se o catálogo da Store disser que é jogo (WhatsApp, Netflix e parecidos ficam de fora).
4. Pastas de jogos comuns, em qualquer disco: `steamapps\common`, `Epic Games`, `XboxGames`, `GOG Games`,
   `Ubisoft Game Launcher\games`, `EA Games`, `Riot Games`, `Games`, `Jogos`.
5. `folders.txt` (ou `pastas.txt`): qualquer programa dentro das suas pastas de jogos (por exemplo `D:\Jogos`).
6. Tela cheia: uma janela que cobre o monitor inteiro.

Navegadores, Discord, Teams, Wallpaper Engine, launchers e programas parecidos já são ignorados por uma lista interna.
Um item por linha, `#` começa um comentário, `.exe` é opcional. As listas são lidas quando o coletor inicia, então
reinicie-o depois de editar:

```powershell
Stop-ScheduledTask 'PhoneBox Games Tab'; Start-ScheduledTask 'PhoneBox Games Tab'
```

Os arquivos ficam na pasta do projeto, ao lado de `bin\`. O [guia ilustrado (PDF, inglês e português)](docs/guide.pdf)
explica as listas passo a passo.

## Como funciona

```
jogo ──FPS/tempo de quadro──▶ memória RTSS ──▶ PhoneBoxGamesTab ──POST /api/push/game (1/s)──▶ agente PhoneBox ──▶ celular
MSI Afterburner ──sensores──▶ memória MAHM ──▶ /api/push/afterburner ───────────┐
Biblioteca LHM incluída ──sensores de hardware──▶ /api/push/lhm ────────────────┴──▶ seletor da fonte
                                                                 └──POST /api/push/playing (ttl 15 s)──▶ regra: abre a aba Games
```

- `collector/`: o coletor (C#, .NET 10). Lê `RTSSSharedMemoryV2`, `MAHMSharedMemory` e LibreHardwareMonitorLib.
  `telemetry-mappings.json` contém layouts de origem e regras editáveis para nomes de sensores.
  O RTSS fornece FPS/tempo por processo; os valores disponíveis de 1% / 0,1% low vêm do Afterburner.
- `widget/games-widget-modern.html`: o seletor de fonte escolhe o envio de hardware do Afterburner ou do LHM; os dados
  do jogo e FPS do RTSS são independentes. `state.pc` do PhoneBox fornece contexto de capacidade dos discos e da RAM.
- O histórico (sessões de 1 minuto ou mais) fica no seu PC, em `%LOCALAPPDATA%\PhoneBoxGamesTab\history.json`.

Opções de linha de comando do `PhoneBoxGamesTab.dll`: `dotnet .\bin\PhoneBoxGamesTab.dll --port <n>`, `--console`
(mostra o estado a cada segundo), `--test` (mostra por 5 segundos o FPS reportado pelo RTSS por processo e os sensores
dos dois leitores de hardware), `--force <exe>` (trata esse programa como o jogo).

## Privacidade

Tudo roda no seu PC e conversa só com o agente do PhoneBox em `127.0.0.1`, exceto:

- **Catálogo da Microsoft Store** (`displaycatalog.mp.microsoft.com`): para apps da Store / Xbox, o coletor envia o nome
  do pacote do app (por exemplo `Editora.Jogo_abc123`) e o idioma e a região de exibição do Windows (por exemplo
  `market=BR&languages=pt-br`) para saber se é jogo e pegar o nome e a arte no seu idioma.
- **Loja da Steam** (`store.steampowered.com`): para jogos da Steam, o coletor envia o app ID do jogo para pegar o
  endereço da capa.
- **Capas** são carregadas pelo celular dos servidores de imagem da Steam e da Microsoft. O endereço de uma capa da
  Steam contém o app ID do jogo, então o servidor de imagens da Steam sabe qual é o jogo.

Nenhuma conta, chave ou arquivo do seu PC é enviado. As consultas acima mostram a esses servidores qual jogo você está
jogando e o idioma e a região do seu Windows.

## Problemas comuns

| Problema | O que fazer |
|---|---|
| Jogo não aparece | Coloque a pasta no `folders.txt` ou o `.exe` no `include.txt`; deixe a janela do jogo na frente. |
| App aparece como jogo | Coloque o `.exe` no `ignore.txt` (as sessões antigas dele saem do histórico no próximo início). |
| "FPS indisponível" | Inicie o RTSS e execute `dotnet .\bin\PhoneBoxGamesTab.dll --test` para verificar os quadros. Para leituras de hardware ausentes, escolha a outra fonte ou ative o sensor correspondente no Afterburner. |
| Nada atualiza | Confira se a tarefa **PhoneBox Games Tab** está rodando e leia `%LOCALAPPDATA%\PhoneBoxGamesTab\collector.log`. |
| Quais programas reportam FPS? | `dotnet .\bin\PhoneBoxGamesTab.dll --test` |

Limites conhecidos: a Steam grava as horas totais quando o jogo fecha, então durante a sessão a aba soma a sessão atual.
O FPS mostrado é a taxa em que o jogo apresenta quadros (como o "FPS" do PresentMon), não o que um monitor com taxa
variável acaba exibindo.

## Agradecimentos

Obrigado a [Ersin Koc](https://github.com/ersinkoc), criador do [PhoneBox](https://github.com/ersinkoc/phonebox).
Este complemento comunitário utiliza o aplicativo, a API local e o widget Custom HTML do PhoneBox; é um projeto
independente e não é afiliado nem endossado pelo projeto PhoneBox.

## Licença

[MIT](LICENSE).
