# Plano de assinatura

> 29/12/2026. **Proposta, adiada pelo usuário.** Complementa o [plano do ModBridge](PLANO-MODBRIDGE.md) e **não bloqueia nada dele**: baixar as DLLs de cada jogo
> pode ser feito e lançado antes.

## Resumo

- **O que falta hoje:** o ModBridge confere a soma de cada download. Isso pega arquivo estragado, mas não alguém que tome a conta do GitHub e troque o arquivo e
  a soma dele.
- **O que a assinatura resolve:** o ModBridge recusa o que não foi aprovado por nós.
- **O que ela não resolve:** banimento por anti-cheat, alarme falso de antivírus e código ruim que nós mesmos aprovarmos. Quem baixa o zip pela primeira vez, pelo
  navegador, também continua confiando no GitHub.

## Condições do usuário

| Condição | Decisão |
| --- | --- |
| Custo | Nenhum |
| Trabalho por versão | Nenhum passo manual na máquina dele |
| Quando | Depois. Não segura a etapa J3 |

## Parte 1. Assinatura nossa

Um par de chaves: a secreta assina a lista de somas; a pública vai dentro do ModBridge e confere. A assinatura fica no GitHub, ao lado dos arquivos, e pode ser
pública.

**Já existe, desligado:** `PackageSignature`, a conferência em `ReleaseSource` e os testes. Como ligar está em [VERSOES.md](../VERSOES.md).

### Onde fica a chave secreta

| Opção | Passo manual | Protege de quem toma a conta do GitHub |
| --- | --- | --- |
| **A. Ambiente protegido do GitHub:** a CI assina depois de um toque em "aprovar", também pelo celular | Um toque | Em parte: quem tomar a conta inteira também aprova |
| **B. Segredo comum do GitHub:** a CI assina sozinha | Nenhum | Não |
| **C. Na máquina do usuário** | Um comando por versão | Sim |

**Recomendação: A.** É a que mais protege sem trabalho na máquina. A C foi descartada pelo passo manual; a B quase não acrescenta nada.

### O que construir

- A versão nasce como **rascunho**, invisível ao público. A CI compila, testa, assina e só então publica.
- A assinatura cobre o programa, o catálogo e a soma de cada DLL de jogo.
- **Chave reserva:** o ModBridge aceita duas chaves públicas. Perder a principal não obriga todo mundo a atualizar à mão.
- **Catálogo antigo é recusado:** cada um tem um número que só cresce, e o ModBridge guarda o último que aceitou.

## Parte 2. Assinatura do Windows

Mostra um editor conhecido no lugar de "Editor desconhecido".

- **Caminho grátis:** [SignPath Foundation](https://signpath.org/terms), para código aberto. A aprovação é incerta: eles recusam programa que contorna proteções, e o
  ModBridge entra em jogos por DLL. Descrever isso com clareza no pedido.
- **Conferir antes de pedir:** se cada versão exige aprovação manual deles ou nossa, e se dá para fazer isso sem a máquina do usuário.
- O aviso do Windows não some na hora: a confiança cresce com os downloads, e a assinatura a leva de uma versão para outra.
- Descartados: certificado pago, pelo custo; e certificado criado em casa, porque o Windows das outras pessoas não confia nele.
- Alarme falso de antivírus: enviar o arquivo à Microsoft para análise, também grátis.

## Etapas

| Etapa | Entrega | Pronto quando |
| --- | --- | --- |
| **S0** | Verificação em duas etapas na conta do GitHub (feita pelo usuário) | Ligada. Pode ser já |
| **S1** | Chaves principal e reserva, ambiente protegido e versão em rascunho | Uma versão de teste sai assinada com um toque |
| **S2** | Chave pública no ModBridge | Arquivo trocado, sem assinatura ou assinado por outra chave é recusado, com o motivo na tela |
| **S3** | Catálogo e DLLs de jogo cobertos | O mesmo teste passa para o conector de um jogo |
| **S4** | Pedido à SignPath | Aprovado, ou negado e anotado aqui |

## O que a J3 deve deixar pronto

Para a assinatura entrar depois sem refazer nada:

1. Um só lugar no código baixa e confere tudo: programa, catálogo e DLLs.
2. O catálogo já nasce com a soma de cada arquivo e com o número que só cresce.
3. A conferência da assinatura já fica no caminho, desligada, como está hoje para o programa.

## Cuidado na virada

Um ModBridge sem a chave aceita versões assinadas ou não. **A primeira versão com a chave precisa ser baixada antes de a proteção valer** para aquela pessoa. A
partir dela, todas as seguintes precisam sair assinadas, senão ninguém é avisado delas.
