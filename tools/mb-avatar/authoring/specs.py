"""Especificações originais dos avatares de exemplo.

Lucy (adulta): alta, atlética e com curvas (ampulheta: busto e quadril cheios,
cintura fina, coxas e glúteos tonificados). Vestido preto curto e justo que
mistura corte de tango (corpete ajustado, fenda alta lateral, frente no meio da
coxa, barra mais longa atrás em pontas) com toques góticos (saia em camadas com
recortes em pétala/pluma na barra, bordado prata discreto nas bordas, gola alta
estruturada, pequenos volumes nos ombros, recortes no tecido). Luvas longas,
botas acima do joelho de salto baixo, cabelo branco-prateado em rabo de cavalo
alto e longo com franja curta (cinza prateado), ornamento prateado no cabelo. Sem venda nos olhos.

Kael: alto, de quem faz musculação (ombros e peitoral largos, braços definidos,
cintura em V, gordura baixa). Cabelo loiro-acinzentado com volume e mechas
claras, repartido de lado com franja varrendo a testa. Casaco longo de couro marrom-escuro
(gola alta, lapelas, ombros estruturados, abas separadas), colete e camisa
pretos, calça tática escura com joelheiras, alças de coldre com fivelas, botas,
luvas sem dedos.

MPFB: macros de 0 a 1 (gender 0 = feminino); ``targets`` são alvos do MPFB
(nome do arquivo sem extensão) com o peso.
"""


def _lr(name: str, v: float) -> dict:
    return {f"l-{name}": v, f"r-{name}": v}


SPECS = {
    "lucy": {
        # corpo aprovado pelo usuário no Studio (base "lucy", cintura -0,5, altura 0,5): referência fixa,
        # o mesmo para todas as roupas
        "macros": {"gender": 0.0, "age": 0.5, "muscle": 0.62, "weight": 0.5, "proportions": 1.0,
                   "height": 0.5, "cupsize": 0.78, "firmness": 0.85,
                   "race": {"caucasian": 0.8, "asian": 0.12, "african": 0.08}},
        "targets": {
            # silhueta
            "measure-waist-circ-decr": 0.5, "measure-hips-circ-incr": 0.2, "buttocks-volume-incr": 0.2,
            "measure-bust-circ-incr": 0.15, "breast-dist-decr": 0.8, "breast-point-decr": 0.7, "breast-trans-up": 1.0, "stomach-tone-incr": 0.6, "measure-shoulder-dist-decr": 0.15,
            **_lr("upperleg-muscle-incr", 0.3), **_lr("lowerleg-muscle-incr", 0.2),
            # rosto adulto e definido
            **_lr("cheek-bones-incr", 0.2), "chin-width-decr": 0.25, "chin-bones-decr": 0.4,
            "nose-point-width-decr": 0.4, "nose-scale-horiz-decr": 0.15, "nose-width1-decr": 0.3, "nose-width2-decr": 0.3,
            "nose-scale-depth-decr": 0.25, "nose-curve-concave": 0.15, "head-oval": 0.5, "forehead-nubian-decr": 0.2,
            **_lr("eye-corner2-up", 0.25), **_lr("eye-bag-decr", 0.6),
        },
        "sculpt": {"linha_ombro": {"graus": 12.0, "desce": 0.010, "canto": 0.028}},     # ombros da referência do vestido
        # rosto da referência aprovada (docs/propostas/lucy): proporções e pele; ver face.py
        "rosto": {"imagem": "lucy.jpg", "meio": 543.0, "olho_y": 542.0, "iris_x": 114.0, "escala": 0.000262, "olho": 1.14,
                  "cranio": 0.95, "ganho": 0.94, "fundo": {"nariz_ponta": 0.5, "nariz_base": 1.9, "labio_cima": 5.5, "arco": 5.5, "labio_meio": 5.5,
                                                              "labio_baixo": 5.5, "labio_baixo_lado": 5.2, "canto_boca": 3.3, "queixo": 3.0},
                  "palpebra": 0.17, "canto_boca": 1.0, "labios": 0.55},
        "makeup": {"lips": (0.55, 0.16, 0.2), "lips_amount": 0.45, "eyes": (0.18, 0.14, 0.2), "eyes_amount": 0.45,
                   "blush": (0.75, 0.38, 0.38), "blush_amount": 0.12,
                   "gain": 0.9},   # pele um pouco menos clara (estourava no sol do jogo)
        "skin": "young_caucasian_female",
        "eyes": "high-poly",
        "eye_color": "grey",
        "iris": (0.33, 0.37, 0.40),      # azul-acinzentado da referência
        "eyebrows": "eyebrow010",
        "shoes": None,      # bota feminina ajustada feita sobre o pé do corpo (o shoes03 é masculino)
        "hair_colors": {"root": (0.55, 0.555, 0.575), "base": (0.74, 0.745, 0.76), "tip": (0.84, 0.842, 0.855),
                        "streak": (0.93, 0.93, 0.94)},     # prata claro da referência
        "outfit": "lucy",
    },
    "kael": {
        "macros": {"gender": 1.0, "age": 0.5, "muscle": 0.95, "weight": 0.38, "proportions": 0.9,
                   "height": 0.9, "cupsize": 0.5, "firmness": 0.5,
                   "race": {"caucasian": 0.85, "asian": 0.1, "african": 0.05}},
        "targets": {
            "torso-vshape-incr": 0.7, "torso-muscle-pectoral-incr": 0.6, "torso-muscle-dorsi-incr": 0.5,
            "measure-shoulder-dist-incr": 0.35, "measure-waist-circ-decr": 0.3, "stomach-tone-incr": 0.7,
            **_lr("upperarm-muscle-incr", 0.6), **_lr("upperarm-shoulder-muscle-incr", 0.6),
            **_lr("lowerarm-muscle-incr", 0.5), **_lr("upperleg-muscle-incr", 0.4),
            "head-square": 0.35, **_lr("cheek-bones-incr", 0.3), "chin-prominent-incr": 0.25,
            "chin-width-incr": 0.15, **_lr("cheek-volume-decr", 0.3), "eyebrows-trans-down": 0.15,
        },
        "makeup": None,
        "skin": "young_caucasian_male",
        "eyes": "high-poly",
        "eye_color": "bluegreen",
        "eyebrows": "eyebrow001",
        "shoes": "shoes03",
        "hair_colors": {"root": (0.47, 0.41, 0.3), "base": (0.6, 0.52, 0.38), "tip": (0.74, 0.67, 0.52),
                        "streak": (0.9, 0.84, 0.66)},
        "outfit": "kael",
    },
}
