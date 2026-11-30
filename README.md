# Gravador de Tela

Gravador de tela para Windows 10/11 (C# / .NET 10, WinForms) com áudio isolado por tela e um editor de corte.

![ícone](app.png)

## Recursos
- **Escolha da tela** por miniaturas ao vivo (atalho `Ctrl+Alt+1, 2, 3…`) **ou de uma janela** (grava mesmo com outras janelas na frente).
- **Áudio só da tela escolhida**: grava apenas o som dos apps que têm janela naquela tela (atualiza sozinho se você mover janelas). Também dá para escolher apps manualmente, gravar todo o PC ou nenhum som, e incluir o microfone.
- **Som só na gravação**: os apps gravados não tocam nos seus alto-falantes, só no vídeo (requer um cabo de áudio virtual, como o [VB-CABLE](https://vb-audio.com/Cable/)).
- **Cursor do mouse** opcional.
- **A janela do programa não aparece nas gravações** (nem a contagem, nem as janelinhas).
- **Qualidade**: Nativa, 4K, 1440p, 1080p ou 720p, com 30 ou 60 FPS (H.264 por hardware + AAC, em MP4).
- **Contagem regressiva de 3 s**; `Ctrl+Alt+R` inicia e para a gravação.
- **Pausar e continuar** (`Ctrl+Alt+P`): o tempo pausado não entra no vídeo.
- **Parar sozinho** depois de 15 min, 30 min, 1 h, 2 h, num horário ou numa **duração escolhida** (horas e minutos).
- **Durante a gravação fica só a bolinha** (não entra no vídeo): clique nela para pausar, continuar ou parar.
- A gravação se prepara **durante a contagem** (inclusive a troca para o VB-CABLE): no "0" ela já começa.
- Com um programa em **tela cheia**, o gravador não mostra avisos nem rouba o foco (a barra de tarefas não aparece).
- **Bolinha de pausa** flutuante durante a gravação (não aparece no vídeo); botão direito para parar ou desenhar.
- **Gravar só uma região** da tela (arraste para escolher a área).
- **Webcam numa bolinha** arrastável (entra no vídeo).
- **Destacar cliques** com um círculo amarelo e **desenhar na tela** durante a gravação (`Ctrl+Alt+D`).
- **Volume dos apps e do microfone** e **redução de ruído** do microfone.
- **Ícone perto do relógio**: gravar, pausar e parar pelo menu; opção "Esconder tudo enquanto grava".
- **Modo compacto**: barra pequena, sempre por cima das outras janelas, para gravar sem a janela grande na frente.
- **Onde salvar**: pasta padrão com "Salvar direto" ou "Perguntar a pasta" (escolhe uma subpasta ou cria uma nova).
- **Editor de corte**: prévia com som, linha do tempo com miniaturas, remover trechos ou manter só uma parte, desfazer, **juntar vídeos**, **colocar texto** e exportar em MP4 ou **GIF animado**.
- **Legendas automáticas** com o Whisper (roda no computador, sem enviar áudio para a internet): exporta em .srt, .vtt ou .txt e pode colocar as legendas dentro do vídeo. Usa a **placa de vídeo dedicada** (NVIDIA/AMD, via Vulkan): uma aula de 29 min é transcrita em ~3,5 min.
- **Idioma misto** para aulas de línguas: "Português com francês/inglês/espanhol" mantém as frases estrangeiras como foram ditas, sem traduzir.
- **Aba Transcrição**: arraste vídeos ou áudios (ou escolha os arquivos) e eles viram texto (.txt) e legenda (.srt), numa fila com andamento. Escolha idioma, qualidade e onde salvar (junto do arquivo ou noutra pasta).
- **Transcrever cada gravação** (aba Transcrição): cada gravação vira .txt e .srt na mesma pasta e com o mesmo nome do vídeo, numa fila em segundo plano (dá para gravar outro vídeo enquanto isso).

## Como compilar e rodar
Requer o .NET 10 SDK.

```powershell
dotnet run
```

Para gerar o executável:

```powershell
dotnet publish -c Release -o publish
```

## Limitações
- O Windows separa o áudio por **programa**, não por tela. Se o mesmo navegador tiver janelas nas duas telas, o som das duas entra na gravação. Use programas diferentes, por exemplo a aula no Edge e o conteúdo gravado no Chrome.
- No modo "Som só na gravação", comece a gravar **antes** de dar play no som (ou dê pausa e play de novo). Um som que já estava tocando pode continuar saindo nos alto-falantes.
- Ainda não dá para trocar de tela no meio de uma gravação.

Mais ideias de recursos estão em [RECURSOS.md](RECURSOS.md).

## Testes por linha de comando
`GravadorTela.exe --selftest <segundos> <tela> <MonitorApps|SelectedApps|System|None> [pid] [saida.mp4]` grava sem interface e mede o vídeo e o áudio gerados.
