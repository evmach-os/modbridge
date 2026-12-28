"""Receitas de material (nós procedurais) das roupas — ver shaders.py.

Cada receita devolve (cor, altura, rugosidade, metal, força do relevo). Os
atributos de vértice usados vêm de garments.py:
  edge  distância até a borda (bainha, pesponto, bordado);
  trim  1 onde a peça leva o acabamento prata;
  panel 0 = tecido principal, 1 = painel/reforço, 2 = metal (fivela, botão, pingente).
Unidades em metros (o avatar no Blender tem ~1,8 m).
"""

from __future__ import annotations

from shaders import Ctx

SILVER = (0.78, 0.8, 0.84)


def _stitches(c: Ctx, dist, offset: float = 0.004, along=None):
    """Pesponto: tracejado paralelo a uma linha (``dist`` = distância com sinal)."""
    x, y, z = c.pos()
    along = along if along is not None else (x + y + z)
    dash = ((along * 900.0).sin()).smooth(-0.1, 0.3)
    return (dist.abs() - offset).line(0.0009) * dash


def _edge_trim(c: Ctx, color, base_h, lace: bool = True):
    """Bordado/acabamento prata ao longo das bordas (atributo ``edge``)."""
    e = c.attr("edge")
    tr = c.attr("trim")
    band = (1.0 - e.smooth(0.009, 0.013)) * tr
    if lace:
        dots = 1.0 - c.voronoi(320.0).smooth(0.16, 0.3)
        vine = ((c.noise(140.0, 2.0) - 0.5).abs()).smooth(0.0, 0.04)
        pattern = (dots * 0.9 + (1.0 - vine) * 0.6 + (e - 0.0025).line(0.0009) + (e - 0.011).line(0.0008)).clamp()
    else:
        pattern = (e - 0.002).line(0.0012) + (e - 0.006).line(0.0008)
        pattern = pattern.clamp()
    m = band * pattern
    color = color.mix(c.rgb(SILVER), m * 0.9)
    h = base_h + m * 0.6 - (e - 0.013).line(0.001) * 0.5 * tr
    return color, h


def satin(base=(0.035, 0.035, 0.042), pleats: bool = False, seams: bool = True, lace: bool = True):
    def r(c: Ctx):
        x, y, z = c.pos()
        weave = c.noise(2600.0, 1.0, stretch=(1, 1, 0.25))
        sheen = c.noise(30.0, 3.0)
        col = c.rgb(base).scale(0.92 + 0.16 * sheen)
        h = weave * 0.12
        panel = c.attr("panel")
        if pleats:   # franzido dos volumes de ombro: sulcos radiais
            pl = ((x * 260.0).sin() * (z * 90.0).sin()).abs()
            h = h + panel * pl * 0.9
            col = col.scale(1.0 - panel * 0.15 * pl)
        if seams:    # costuras do corpete (princesa, frente e costas) e lateral
            ps = (x.abs() - 0.07).line(0.0016)
            nx, ny, nz = c.normal()
            side = (nx.abs() - 0.82).line(0.03)
            h = h - (ps + side) * 0.7 + _stitches(c, x.abs() - 0.07, 0.004, z) * 0.35
            col = col.mix(c.rgb(SILVER), _stitches(c, x.abs() - 0.07, 0.004, z) * 0.25)
        metal = (panel - 1.5).smooth(0.0, 0.2)
        col = col.mix(c.rgb(SILVER), metal)
        col, h = _edge_trim(c, col, h, lace)
        return col, h, 0.32, 0.0, 0.6
    return r


def cetim(body=None, base=(0.030, 0.030, 0.036), forro=(0.70, 0.71, 0.74)):
    """Cetim preto do vestido: dobras largas com brilho, vivo prata fino nas bordas; com ``body`` (o corpete), as
    costuras e o vivo em curva da gola às axilas. ``bordado``: faixa bordada; ``forro``: verso claro da saia."""
    def r(c: Ctx):
        x, y, z = c.pos()
        weave = c.noise(2600.0, 1.0, stretch=(1, 1, 0.25))
        dobra = c.noise(5.0, 1.0, stretch=(1, 1, 2.2)).smooth(0.25, 0.80)
        col = c.rgb(base).scale(0.92 + 0.22 * dobra)
        h = weave * 0.10 + dobra * 0.35
        f = c.attr("forro")
        col = col.mix(c.rgb(forro).scale(0.86 + 0.2 * dobra), f)
        if body is not None:
            ps = (x.abs() - 0.07).line(0.0016)
            nx, ny, nz = c.normal()
            h = h - (ps + (nx.abs() - 0.82).line(0.03)) * 0.7
            frente = 1.0 - (y - (body.front_y + 0.07)).smooth(0.0, 0.01)
            alt = z - (body.neck - 0.030) + (x.abs() * (1 / 0.13)).pow(1.3) * 0.105
            vivo = (alt * 0.75).line(0.0021) * frente * (1.0 - (x.abs() - 0.150).smooth(0.0, 0.004))
            col = col.mix(c.rgb(SILVER), vivo * 0.9)
            h = h + vivo * 0.6
        metal = (c.attr("panel") - 1.5).smooth(0.0, 0.2)
        col = col.mix(c.rgb(SILVER).scale(0.8), metal)
        e, tr = c.attr("edge"), c.attr("trim")
        fino = ((e - 0.0022).line(0.0017) * tr).clamp()
        dots = 1.0 - c.voronoi(260.0).smooth(0.16, 0.3)
        vine = 1.0 - ((c.noise(110.0, 2.0) - 0.5).abs()).smooth(0.0, 0.04)
        faixa = (1.0 - e.smooth(0.017, 0.021)) * tr * c.attr("bordado").smooth(0.02, 0.25)
        prata = (fino + faixa * (dots * 0.9 + vine * 0.6 + (e - 0.018).line(0.0010))).clamp()
        col = col.mix(c.rgb(SILVER), prata * 0.9)
        h = h + prata * 0.6
        return col, h, 0.28, 0.0, 0.6
    return r


def meia_fina(cor=(0.040, 0.030, 0.030), pele=(0.115, 0.072, 0.062)):
    """Meia escura: a cor da pele aparece de leve onde a perna está de frente (joelho e coxa)."""
    def r(c: Ctx):
        x, y, z = c.pos()
        nx, ny, nz = c.normal()
        malha = c.noise(2200.0, 1.0)
        frente = (0.0 - ny).smooth(0.55, 1.0)
        col = c.rgb(cor).mix(c.rgb(pele), frente * 0.55).scale(0.94 + 0.12 * malha)
        return col, malha * 0.08, 0.5, 0.0, 0.4
    return r


def leather(base, grain: float = 700.0, wear=(0.55, 0.3, 0.25), seams=None, rough: float = 0.42,
            panel_color=None, trim_silver: bool = False):
    def r(c: Ctx):
        x, y, z = c.pos()
        g = c.voronoi(grain).smooth(0.0, 0.55)
        crease = c.noise(28.0, 6.0, stretch=(1, 1, 3.2))
        var = c.noise(4.0, 3.0)
        fine = c.noise(160.0, 4.0)
        col = c.rgb(base).scale(0.78 + 0.34 * var + 0.12 * fine)
        col = col.scale(1.0 - 0.22 * crease.smooth(0.55, 0.72))
        e = c.attr("edge")
        worn = (1.0 - e.smooth(0.0, 0.012)) * 0.35 + (c.pointiness() - 0.5).smooth(0.0, 0.08) * 0.2
        col = col.mix(c.rgb(wear), worn)
        h = g * 0.25 + crease.smooth(0.5, 0.75) * 0.5
        # bainha/pesponto perto das bordas
        st = _stitches(c, e, 0.007)
        h = h + st * 0.4 - (e - 0.0045).line(0.0012) * 0.4
        col = col.scale(1.0 - st * 0.25)
        if seams is not None:
            for s in seams(c):
                h = h - s.line(0.0018) * 0.8 + _stitches(c, s, 0.004, z) * 0.4
        panel = c.attr("panel")
        if panel_color is not None:
            col = col.mix(c.rgb(panel_color).scale(0.8 + 0.3 * var), (panel - 0.5).smooth(0.0, 0.2) *
                          (1.0 - (panel - 1.5).smooth(0.0, 0.2)))
        metal = (panel - 1.5).smooth(0.0, 0.2)
        col = col.mix(c.rgb(SILVER).scale(0.85 + 0.2 * fine), metal)
        if trim_silver:
            col, h = _edge_trim(c, col, h, lace=False)
        return col, h, rough, 0.0, 0.5
    return r


def fabric(base, panel_color=None, rib: bool = False, seams=None, silver_lines=None, knees=None, rough=0.7,
           trim_silver: bool = False):
    def r(c: Ctx):
        x, y, z = c.pos()
        twill = c.noise(1800.0, 1.0, stretch=(1, 1, 0.3)) * 0.5 + ((x + z) * 3000.0).sin() * 0.25
        var = c.noise(8.0, 3.0)
        col = c.rgb(base).scale(0.85 + 0.25 * var + 0.08 * twill)
        h = twill * 0.15
        panel = c.attr("panel")
        if panel_color is not None:
            pm = (panel - 0.5).smooth(0.0, 0.2) * (1.0 - (panel - 1.5).smooth(0.0, 0.2))
            col = col.mix(c.rgb(panel_color).scale(0.85 + 0.25 * var), pm)
            if rib:
                h = h + pm * ((z * 1100.0).sin()).smooth(0.2, 0.9) * 0.6
        if seams is not None:
            for s in seams(c):
                h = h - s.line(0.0016) * 0.7 + _stitches(c, s, 0.0035, z) * 0.3
        if silver_lines is not None:
            for s in silver_lines(c):
                col = col.mix(c.rgb(SILVER), s.line(0.0016))
                h = h + s.line(0.0016) * 0.4
        e = c.attr("edge")
        h = h - (e - 0.006).line(0.0012) * 0.5 + _stitches(c, e, 0.004) * 0.3
        metal = (panel - 1.5).smooth(0.0, 0.2)
        col = col.mix(c.rgb(SILVER), metal)
        if trim_silver:
            col, h = _edge_trim(c, col, h, lace=False)
        return col, h, rough, 0.0, 0.55
    return r


def lona(base, seams=None):
    """Tecido encerado fosco: trama, vincos largos, desgaste leve nas bordas e pesponto."""
    def r(c: Ctx):
        x, y, z = c.pos()
        trama = c.noise(1500.0, 2.0)
        vinco = c.noise(22.0, 5.0, stretch=(1, 1, 2.6))
        var = c.noise(5.0, 4.0)
        e = c.attr("edge")
        col = c.rgb(base).scale(0.70 + 0.55 * var + 0.10 * trama)
        col = col.scale(1.0 - 0.28 * vinco.smooth(0.52, 0.70))
        gasto = (1.0 - e.smooth(0.0, 0.010)) * 0.30 + (c.pointiness() - 0.5).smooth(0.0, 0.08) * 0.25
        col = col.mix(c.rgb(tuple(3.2 * v for v in base)), gasto)
        h = trama * 0.10 + vinco.smooth(0.45, 0.75) * 0.7
        st = _stitches(c, e, 0.007)
        h = h + st * 0.4 - (e - 0.0045).line(0.0012) * 0.5
        col = col.scale(1.0 - (e - 0.0045).line(0.0014) * 0.35)
        for s in (seams(c) if seams else ()):
            h = h - s.line(0.0018) * 0.8 + _stitches(c, s, 0.004, z) * 0.4
            col = col.scale(1.0 - s.line(0.0018) * 0.45)
        return col, h, 0.86, 0.0, 0.5
    return r


def tech(base=(0.045, 0.045, 0.05), graphite=(0.16, 0.165, 0.18)):
    """Traje técnico: centro preto, laterais grafite com nervuras, linhas prata nas divisões."""
    def r(c: Ctx):
        x, y, z = c.pos()
        nx, ny, nz = c.normal()
        side = nx.abs().smooth(0.5, 0.56)
        var = c.noise(10.0, 3.0)
        weave = c.noise(2400.0, 1.0)
        col = c.rgb(base).scale(0.85 + 0.25 * var).mix(c.rgb(graphite).scale(0.85 + 0.25 * var), side)
        h = weave * 0.12 + side * ((z * 1000.0).sin()).smooth(0.3, 0.95) * 0.5
        div = nx.abs() - 0.53
        piping = div.line(0.03)
        col = col.mix(c.rgb(SILVER), piping * 0.9)
        h = h + piping * 0.5 - (div - 0.05).line(0.02) * 0.4 + _stitches(c, div * 0.05, 0.002, z) * 0.3
        panel = c.attr("panel")
        plate = (panel - 0.5).smooth(0.0, 0.2) * (1.0 - (panel - 1.5).smooth(0.0, 0.2))
        col = col.mix(c.rgb(graphite).scale(0.9 + 0.2 * var), plate)
        metal = (panel - 1.5).smooth(0.0, 0.2)
        col = col.mix(c.rgb(SILVER), metal)
        col, h = _edge_trim(c, col, h, lace=False)
        return col, h, 0.72, 0.0, 0.55
    return r


def silver_enamel():
    """Ornamento: prata polida com esmalte escuro (contraste com o cabelo claro)."""
    def r(c: Ctx):
        e = c.attr("edge")
        enamel = e.smooth(0.004, 0.006)
        fine = c.noise(300.0, 3.0)
        col = c.rgb(SILVER).scale(0.95 + 0.15 * fine).mix(c.rgb((0.05, 0.07, 0.16)), enamel)
        h = enamel * -0.6 + (e - 0.005).line(0.0008) * 0.8
        return col, h, 0.25, 0.0, 0.6
    return r


def materials_for(outfit: str, body) -> dict:
    """Materiais (receitas) usados pela roupa."""
    from shaders import build_material as B
    if outfit in ("lucy", "lucy_traje"):
        def knee_seams(c):
            x, y, z = c.pos()
            return [((x - body.knee_l.x) ** 2 * 1.0 + (z - body.knee_l.z) ** 2).pow(0.5) - 0.05,
                    ((x - body.knee_r.x) ** 2 * 1.0 + (z - body.knee_r.z) ** 2).pow(0.5) - 0.05,
                    x.abs() * 0.0 + (y - (body.knee_l.y + 0.05))]
        return {
            "satin_gothic": B("satin_gothic", cetim(body)),
            "satin_skirt": B("satin_skirt", cetim()),
            "tights": B("tights", meia_fina()),
            "glove_satin": B("glove_satin", leather((0.03, 0.03, 0.035), grain=1500.0, wear=(0.12, 0.12, 0.14),
                                                    rough=0.6, trim_silver=True)),
            "boot_leather": B("boot_leather", leather((0.03, 0.03, 0.034), grain=900.0, wear=(0.13, 0.13, 0.15),
                                                      rough=0.62, seams=knee_seams, trim_silver=True,
                                                      panel_color=(0.008, 0.008, 0.009))),   # sola e salto
            "tech_suit": B("tech_suit", tech()),
            "tech_glove": B("tech_glove", leather((0.06, 0.06, 0.066), grain=1300.0, wear=(0.2, 0.2, 0.22),
                                                  rough=0.65, trim_silver=True)),
            "ornament": B("ornament", silver_enamel()),
        }

    if outfit == "iris":
        m = materials_for("lucy_traje", body)
        m["jaqueta"] = B("jaqueta", lona((0.040, 0.043, 0.055)))
        return m

    def coat_seams(c):
        x, y, z = c.pos()
        nx, ny, nz = c.normal()
        return [x * (ny.smooth(0.2, 0.4)) + (1.0 - ny.smooth(0.2, 0.4)) * 0.5,    # meio das costas
                (nz - 0.55),                                                    # ombro/manga
                (nx.abs() - 0.9)]                                               # lateral

    def pants_seams(c):
        x, y, z = c.pos()
        nx, ny, nz = c.normal()
        return [nx.abs() - 0.92, ((x - body.knee_l.x) ** 2 + (z - body.knee_l.z) ** 2).pow(0.5) - 0.07,
                ((x - body.knee_r.x) ** 2 + (z - body.knee_r.z) ** 2).pow(0.5) - 0.07]

    def shirt_seams(c):
        x, y, z = c.pos()
        nx, ny, nz = c.normal()
        return [nx.abs() - 0.9, x.abs() - 0.003]

    return {
        "coat_leather": B("coat_leather", lona((0.032, 0.034, 0.040), coat_seams)),
        "shirt_vest": B("shirt_vest", fabric((0.03, 0.03, 0.034), panel_color=(0.1, 0.1, 0.105),
                                             seams=shirt_seams)),
        "pants": B("pants", fabric((0.09, 0.095, 0.1), panel_color=(0.07, 0.072, 0.078), rib=True,
                                   seams=pants_seams)),
        "glove_leather": B("glove_leather", leather((0.035, 0.035, 0.035), grain=1300.0, wear=(0.16, 0.16, 0.16))),
        "boot_brown": B("boot_brown", leather((0.045, 0.045, 0.05), grain=800.0, wear=(0.2, 0.2, 0.22),
                                              panel_color=(0.02, 0.02, 0.022))),
        "straps": B("straps", leather((0.06, 0.062, 0.07), grain=800.0, wear=(0.25, 0.25, 0.28),
                                      panel_color=(0.05, 0.05, 0.056))),
    }
