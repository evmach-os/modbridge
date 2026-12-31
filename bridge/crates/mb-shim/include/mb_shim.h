/*
 * mb_shim.h — API C do mb-shim: cliente Game Link reaproveitável para shims nativos (Skyrim primeiro; depois BG3,
 * Witcher 3, Cyberpunk). Contrato: docs/CONTRACTS.md §6 (Game Link) e §22; desenho: modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/README.md.
 *
 * Regras:
 *  - Nenhuma função bloqueia: a rede, o Hello, a reconexão (0,5 s → 5 s), o heartbeat (LinkPing/LinkPong) e o
 *    ResyncRequest rodam numa thread do mb-shim. Pode chamar tudo da thread principal do jogo, uma vez por frame.
 *  - Mensagens entram e saem em JSON no mapeamento canônico do proto3 (nomes em lowerCamelCase, int64 como string,
 *    oneof pelo nome do campo, enums pelo nome; ex.: {"requestId":"7","controlCompanion":{...}}). Os tipos são os de
 *    proto/modbridge/v1 (Command, CommandResult, TickSnapshot, Event, Capability).
 *  - Strings recebidas são UTF-8 terminadas em zero. Strings devolvidas pelo mb-shim (char*) são liberadas com
 *    mb_shim_free. Ponteiros de entrada só precisam valer durante a chamada.
 *  - Filas com teto: se o bridge sumir, resultados/eventos/snapshots mais antigos são descartados (nunca cresce sem
 *    limite nem trava o jogo). Ao reconectar, o mb-shim pede um snapshot completo (mb_shim_take_resync).
 */
#ifndef MB_SHIM_H
#define MB_SHIM_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define MB_PROTOCOL_MAJOR 1
#define MB_PROTOCOL_MINOR 15

typedef struct MbShim MbShim;

/* Níveis de log (iguais aos do tracing). */
enum { MB_LOG_ERROR = 1, MB_LOG_WARN = 2, MB_LOG_INFO = 3, MB_LOG_DEBUG = 4, MB_LOG_TRACE = 5 };

/* Estado da conexão. */
enum { MB_STATE_DISCONNECTED = 0, MB_STATE_CONNECTING = 1, MB_STATE_CONNECTED = 2, MB_STATE_REJECTED = 3 };

/*
 * Cria o cliente e começa a conectar. config_json:
 * {
 *   "game": "skyrim", "gameVersion": "1.7.104", "shimVersion": "0.5.0", "instanceId": "<guid>",
 *   "side": "SIDE_BOTH",                    // opcional; padrão SIDE_BOTH
 *   "address": "127.0.0.1:47800",          // opcional; senão MODBRIDGE_GAMELINK, senão modbridge.toml [link] address,
 *                                          // senão 127.0.0.1:47800 (a variável vence o arquivo: dev/testes apontam
 *                                          // outro bridge sem editar o arquivo instalado no jogo)
 *   "configPath": "<pasta>/modbridge.toml", // opcional: lido se existir (chaves: [link] address, enabled; [log] level,
 *                                          // path — relativo à pasta do arquivo). enabled = false: nunca conecta.
 *   "logPath": "<arquivo>.log",             // opcional (vence o [log] path): log em arquivo (rotaciona em 5 MB → .1)
 *   "capabilities": [ {Capability}, ... ],  // as do Hello
 *   "helloExtra": { "<chave>": {Value} }    // Hello.extra (o mb-shim acrescenta "mb_shim" = versão)
 * }
 * Chaves desconhecidas são erro. "game" é obrigatório; "instanceId" vazio gera um id (avisa no log).
 * Devolve NULL só se o JSON for inválido (o motivo vai para o log, se houver logPath).
 */
MbShim *mb_shim_create(const char *config_json);

/* Manda Goodbye (se conectado), para a thread e libera. Seguro com NULL. É a única chamada que espera: no máximo
 * ~1,5 s (sem bridge, retorna na hora). Não chame de DllMain (loader lock). */
void mb_shim_destroy(MbShim *shim);

/* MB_STATE_*. */
int mb_shim_state(const MbShim *shim);

/* Id de sessão do HelloAck ("" se não conectado). Liberar com mb_shim_free. */
char *mb_shim_session_id(const MbShim *shim);

/* Troca as capacidades (vale para o próximo Hello e, se conectado, envia CapabilitiesUpdate com reason). */
void mb_shim_set_capabilities(MbShim *shim, const char *capabilities_json_array, const char *reason);

/* Troca o Hello.extra (ex.: o mundo mudou). Vale a partir do próximo Hello (reconexão); não manda nada agora. */
void mb_shim_set_hello_extra(MbShim *shim, const char *extra_json_object);

/*
 * Próximo Command recebido (JSON), ou NULL se a fila estiver vazia. Chame em laço até NULL, uma vez por frame.
 * Comandos que passaram do timeoutMs na fila (padrão 2000 ms) não são entregues: o mb-shim já responde
 * RESULT_CODE_TIMEOUT por você. Ao reconectar, comandos da conexão anterior são descartados.
 */
char *mb_shim_poll_command(MbShim *shim);

/* Envia um CommandResult (JSON). Ignorado se desconectado ou se requestId não é de um comando pendente desta conexão
 * (resposta de antes de uma reconexão, duplicada ou de comando já vencido). */
void mb_shim_send_result(MbShim *shim, const char *result_json);

/*
 * Envia um TickSnapshot (JSON). Os eventos de mb_shim_emit_event pendentes entram nele (campo events).
 * O mb-shim preenche seq (crescente, recomeça em 1 a cada conexão; o valor enviado é ignorado) e side (se vazio, o do
 * create). Desconectado: descartado, e mb_shim_take_resync volta a dar 1.
 */
void mb_shim_send_snapshot(MbShim *shim, const char *snapshot_json);

/*
 * Protocolo 1.12: chame quando o jogo conferiu o estado e não havia nada a mandar. captured_us = quando conferiu (Unix
 * epoch, us; 0 = agora). O estado também fica em memória compartilhada (CONTRACTS 8.3), e isto diz que ele ainda vale.
 * No snapshot, capturedUs e captureCostUs dizem quando o estado foi lido e quanto tomou da thread do jogo.
 */
void mb_shim_state_unchanged(MbShim *shim, int64_t captured_us);

/*
 * Enfileira um Event (JSON). Sai no próximo snapshot ou, se nenhum vier em 50 ms, num snapshot só com eventos
 * (gameTimeMs = o do último snapshot do jogo). timestampMs vazio = agora. Logo depois de conectar, espera até 1 s
 * pelo snapshot completo do jogo. Guarda no máximo 1024 (descarta os mais antigos), também desconectado.
 */
void mb_shim_emit_event(MbShim *shim, const char *event_json);

/*
 * Protocolo 1.11 (co-op): poses, sem resposta. poll: próximo CoopPoseFrame (JSON) de outro computador, ou NULL; em laço,
 * uma vez por frame; liberar com mb_shim_free. send: o quadro com as entidades compartilhadas; desconectado, descarta.
 */
char *mb_shim_poll_coop_poses(MbShim *shim);
void mb_shim_send_coop_poses(MbShim *shim, const char *frame_json);

/*
 * Protocolo 1.13 (VR, CONTRACTS 27): cabeça, mãos e botões (VrFrame em JSON), sem resposta. Chame a cada quadro com o VR
 * ligado, e uma vez quando ele desligar ou falhar (status.active = false, com o motivo em status.failure). Todo quadro vai
 * para a memória compartilhada; pelo bridge vão até 30 por segundo. A vibração chega em mb_shim_poll_command (vrHaptics).
 */
void mb_shim_send_vr_frame(MbShim *shim, const char *frame_json);

/* Reconhece gestos nesses quadros e manda o evento vr.gesture com este jogador em source ("" = sem source). NULL desliga
 * (padrão). */
void mb_shim_set_vr_gestures(MbShim *shim, const char *player_id);

/* 1 se o bridge pediu resync (ou acabou de conectar) desde a última chamada: mande um snapshot com full = true. */
int mb_shim_take_resync(MbShim *shim);

/* Log pelo mb-shim (arquivo + depurador; level = MB_LOG_*). Aceita shim NULL. */
void mb_shim_log(MbShim *shim, int level, const char *message);

/* Libera strings devolvidas pelo mb-shim. Seguro com NULL. */
void mb_shim_free(char *s);

/* Versão do mb-shim ("0.5.0"). String estática: não liberar. */
const char *mb_shim_version(void);

#ifdef __cplusplus
}
#endif

#endif /* MB_SHIM_H */
