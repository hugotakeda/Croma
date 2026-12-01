# Croma 0.3.1

Croma é um aplicativo portátil em português para trocar os ajustes de cor do monitor por jogo ou situação. Use o executável portátil no Windows 10 ou 11 x64 com .NET Framework 4.8. O aplicativo funciona na conta do usuário e mantém os perfis em `%LOCALAPPDATA%\Croma`.

[Baixar Croma 0.3.1 para Windows x64](https://github.com/hugotakeda/Croma/raw/refs/heads/main/dist/Croma-0.3.1.exe)

## Uso

1. Clique em **Adicionar jogo**. Use **Em execução** para selecionar a janela do jogo, **Instalados** para buscar na Steam ou na Epic Games, ou **Adicionar manualmente** para informar o `.exe`. Para criar outro perfil de situação, use o **+** ao lado de **Situações**.
2. Ajuste brilho digital, gama, intensidade das cores e temperatura.
3. Use **Aplicar perfil** para ativar o perfil manualmente. Em **Monitor de saída**, você pode escolher uma tela fixa ou usar **Seguir monitor do jogo**, a opção padrão. Quando nenhum jogo do perfil está em primeiro plano, o Croma usa a tela escolhida ou o monitor principal.
4. Ative **Ativação automática** e volte ao jogo. O Croma identifica a tela que contém a janela do jogo, verifica os ajustes no driver após a entrada em foco e faz novas tentativas se a tela cheia ou o driver substituir os valores. Ao sair do jogo ou mudar de tela, o Croma restaura os ajustes da tela anterior.
5. Para alternar entre várias configurações do mesmo jogo, duplique o perfil pelo menu ao lado de **Editar perfil**. Você pode definir qual perfil tem prioridade para aquele executável em **Preferir na ativação automática**. Um caminho completo tem prioridade sobre um nome genérico de executável.

Com a ativação automática ligada, o **X** leva o Croma para a bandeja. Use **Sair** no menu da bandeja para encerrar. Um perfil aplicado manualmente tem prioridade até você clicar em **Retomar automático**, **Restaurar monitor** ou sair do aplicativo. **Restaurar monitor** pausa a ativação automática. **Importar** adiciona novos perfis à biblioteca e **Exportar** salva a biblioteca em JSON.

Na primeira abertura da 0.2, o Croma remove os jogos de exemplo da 0.1 que ainda têm os valores originais. Se estiver usando a versão anterior, feche-a pela bandeja antes de abrir a atualização.

A busca consulta os arquivos de instalação locais e as janelas abertas. Quando a Steam só oferece o diretório do jogo, o Croma pode sugerir um executável ou pedir que você o escolha. Com o jogo aberto, prefira a aba **Em execução** para vincular o processo da janela. [Manifestos da Steam](https://partner.steamgames.com/doc/sdk/uploading) · [Manifestos da Epic Games](https://dev.epicgames.com/documentation/unreal-engine/academic-installation-of-unreal-engine?lang=en-US)

## Compatibilidade

- Brilho digital, gama e temperatura usam a curva SDR do Windows. O driver precisa aceitar a curva, e jogos em tela cheia ou alterações de modo podem substituí-la. [Documentação da Microsoft](https://learn.microsoft.com/windows/win32/api/wingdi/nf-wingdi-setdevicegammaramp)
- O controle **Vibrância** usa a saturação do driver AMD ou o Digital Vibrance da NVIDIA. O painel **Monitor de saída** informa o suporte detectado. Em uma configuração AMD com monitores idênticos, o suporte depende de o driver apresentar saídas distinguíveis. [SDK AMD ADL](https://github.com/GPUOpen-LibrariesAndSDKs/display-library) · [NVAPI da NVIDIA](https://github.com/NVIDIA/nvapi)
- A aplicação dos ajustes está disponível em SDR.
- Se a barra inferior indicar que o jogo ou o driver continua substituindo os ajustes, teste o modo **Janela sem bordas**. No AMD Software: Adrenalin Edition, valores de **Cor personalizada** de um perfil de jogo podem prevalecer sobre a configuração global. [Cor personalizada da AMD](https://www.amd.com/en/resources/support-articles/faqs/DH3-021.html) · [Gama em tela cheia no Windows](https://learn.microsoft.com/windows/win32/direct3ddxgi/using-gamma-correction)
- Croma registra a calibração anterior antes de aplicar ajustes. Se o processo for interrompido, a próxima abertura tenta restaurá-la no monitor de origem. Se o monitor estiver desconectado ou tiver passado para HDR, o aplicativo preserva o registro para uma tentativa futura em SDR. Se o registro estiver corrompido, o Croma guarda uma cópia e passa a registrar novamente os valores atuais do monitor.

## Compilar e verificar

No Windows x64, abra o PowerShell na pasta extraída e execute `./Build.ps1`. O script utiliza o compilador e as bibliotecas WPF do .NET Framework e incorpora a interface e o ícone ao executável.

O executável aceita `--diagnose CAMINHO.txt` para ler os recursos dos monitores, `--discover-games CAMINHO.txt` para listar os jogos encontrados localmente e `--self-test CAMINHO.txt` para verificar a descoberta, a migração, os perfis e a restauração simulada. Use `--snapshot CAMINHO.png` e `--snapshot-dialogs PASTA` para renderizar a interface com dados de demonstração.
