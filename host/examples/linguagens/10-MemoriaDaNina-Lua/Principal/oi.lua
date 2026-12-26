return component({
  onStart = function(ctx)
    local nina = ctx.memory("Nina")
    ctx.log.info(string.format("Nina acordou com %d lembrança(s).", nina.episodeCount))
    nina.setFact("ultimoInicio", ctx.time.now)
  end,
})
