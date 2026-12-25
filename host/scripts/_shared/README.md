# scripts/_shared

Arquivos `.cs` desta pasta (inclusive subpastas) são **compilados junto com cada script** de `scripts/`.
Use para código reaproveitado entre scripts: constantes, extensões, comportamentos próprios
(subclasses de `Behavior`), records de estado etc.

```csharp
// scripts/_shared/Rotas.cs
public static class Rotas
{
    public static Vec3[] Quadrado(Vec3 centro, double lado) =>
    [
        centro + new Vec3(lado, 0, 0),
        centro + new Vec3(0, 0, lado),
        centro - new Vec3(lado, 0, 0),
        centro - new Vec3(0, 0, lado),
    ];
}
```

Regras:

- Cada script recebe **a sua própria cópia** compilada destes arquivos (assemblies separados). Campos
  estáticos aqui **não** são compartilhados entre scripts e são zerados a cada recarga. Estado que precisa
  durar vai em `ctx.State`.
- Salvar um arquivo desta pasta recarrega **todos** os scripts (o estado de cada um é preservado).
- Não coloque aqui classes que implementem `IModScript`: elas seriam carregadas como script em cada arquivo.
- Os mesmos usings globais dos scripts valem aqui (`System`, `System.Linq`, `System.Threading.Tasks`,
  `ModBridge.Sdk`, `ModBridge.Scripting`, `ModBridge.Protocol.V1`...).
- Arquivos que começam com `_` ou `.` na pasta `scripts/` também não são carregados como script.
