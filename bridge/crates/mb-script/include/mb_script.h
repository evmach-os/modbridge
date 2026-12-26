/* Motor de scripts Lua, JavaScript e TypeScript (mb_script.dll). Textos em UTF-8, com tamanho; dados em JSON.
 *
 * Carregar:  {"language":"lua"|"javascript","files":{"Acoes/a.lua":"..."},"types":{...},"limits":{"memory":bytes,"sliceMs":n,"loadMs":n}}
 *            (tipos: src/lib.rs, `Types`)
 *            → {"components":[{"file","functions","fields"}]} ou {"errors":[{"kind","file","line","column","message"}]}
 * Trecho:    → [{"type":"call","task","call","name","args"} | {"type":"done","task","result"} |
 *               {"type":"failed"|"unhandled","task","error"}]
 *
 * Todo mb_script_text devolvido é solto com mb_script_free. Um motor aceita chamadas de qualquer thread, uma por vez;
 * a função síncrona não pode chamar o mesmo motor. */
#ifndef MB_SCRIPT_H
#define MB_SCRIPT_H
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif

typedef struct mb_script_engine mb_script_engine;
typedef struct mb_script_reply mb_script_reply;
typedef struct { uint8_t *data; size_t len; size_t cap; } mb_script_text;

/* Função respondida na hora (registro, estado). Responde com mb_script_answer antes de voltar. */
typedef void (*mb_script_sync)(void *user, const uint8_t *name, size_t name_len, const uint8_t *args, size_t args_len,
                               mb_script_reply *reply);

/* Versão deste contrato. */
uint32_t mb_script_abi(void);
/* Nulo com erro; `out` recebe os componentes ou os erros. */
mb_script_engine *mb_script_load(const uint8_t *request, size_t len, mb_script_sync sync, void *user, mb_script_text *out);
mb_script_text mb_script_start(mb_script_engine *e, uint64_t task, size_t component, const uint8_t *function,
                               size_t function_len, const uint8_t *args, size_t args_len);
/* ok = 0: `value` é a mensagem de erro; senão, o JSON da resposta. */
mb_script_text mb_script_resume(mb_script_engine *e, uint64_t call, int32_t ok, const uint8_t *value, size_t len);
mb_script_text mb_script_cancel(mb_script_engine *e, uint64_t task);
size_t mb_script_memory(mb_script_engine *e);
void mb_script_answer(mb_script_reply *reply, int32_t ok, const uint8_t *value, size_t len);
void mb_script_free(mb_script_text text);
void mb_script_close(mb_script_engine *e);

#ifdef __cplusplus
}
#endif
#endif
