"""Matemática 3D mínima (stdlib): vetores, matrizes 3x3 e transformações TRS.

Convenção: vetores coluna. Uma matriz 3x3 é uma tupla de 9 floats linha a
linha (m[r*3+c]). ``Xf`` (R, t, s) leva p para R·(s·p) + t, como o NiTransform.

O NIF grava a rotação de forma que, lida linha a linha, ela já é a matriz de
vetor coluna que leva do espaço local para o espaço do pai (conferido em
``tests/test_skeleton.py`` contra as transformações de pele dos corpos vanilla).
"""

from __future__ import annotations

import math
from dataclasses import dataclass

Vec = tuple[float, float, float]
Mat = tuple[float, ...]

I3: Mat = (1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0)


def add(a: Vec, b: Vec) -> Vec: return (a[0] + b[0], a[1] + b[1], a[2] + b[2])
def sub(a: Vec, b: Vec) -> Vec: return (a[0] - b[0], a[1] - b[1], a[2] - b[2])
def scale(a: Vec, s: float) -> Vec: return (a[0] * s, a[1] * s, a[2] * s)
def dot(a: Vec, b: Vec) -> float: return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def cross(a: Vec, b: Vec) -> Vec:
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def length(a: Vec) -> float: return math.sqrt(dot(a, a))


def normalize(a: Vec) -> Vec:
    n = length(a)
    return (0.0, 0.0, 0.0) if n < 1e-12 else (a[0] / n, a[1] / n, a[2] / n)


def lerp(a: Vec, b: Vec, t: float) -> Vec:
    return (a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t)


def mmul(a: Mat, b: Mat) -> Mat:
    return tuple(sum(a[r * 3 + k] * b[k * 3 + c] for k in range(3)) for r in range(3) for c in range(3))


def mvec(m: Mat, v: Vec) -> Vec:
    return (m[0] * v[0] + m[1] * v[1] + m[2] * v[2],
            m[3] * v[0] + m[4] * v[1] + m[5] * v[2],
            m[6] * v[0] + m[7] * v[1] + m[8] * v[2])


def transpose(m: Mat) -> Mat:
    return (m[0], m[3], m[6], m[1], m[4], m[7], m[2], m[5], m[8])


def det(m: Mat) -> float:
    return (m[0] * (m[4] * m[8] - m[5] * m[7]) - m[1] * (m[3] * m[8] - m[5] * m[6])
            + m[2] * (m[3] * m[7] - m[4] * m[6]))


def axis_angle(axis: Vec, ang: float) -> Mat:
    x, y, z = normalize(axis)
    c, s = math.cos(ang), math.sin(ang)
    C = 1 - c
    return (c + x * x * C, x * y * C - z * s, x * z * C + y * s,
            y * x * C + z * s, c + y * y * C, y * z * C - x * s,
            z * x * C - y * s, z * y * C + x * s, c + z * z * C)


def rotation_between(a: Vec, b: Vec) -> Mat:
    """Menor rotação que leva a direção ``a`` em ``b``."""
    a, b = normalize(a), normalize(b)
    c = max(-1.0, min(1.0, dot(a, b)))
    ax = cross(a, b)
    if length(ax) < 1e-9:
        if c > 0:
            return I3
        # 180°: qualquer eixo perpendicular
        perp = cross(a, (1.0, 0.0, 0.0))
        if length(perp) < 1e-6:
            perp = cross(a, (0.0, 1.0, 0.0))
        return axis_angle(perp, math.pi)
    return axis_angle(ax, math.acos(c))


def quat_to_mat(q) -> Mat:
    """Quaternion glTF (x, y, z, w) → matriz."""
    x, y, z, w = q
    return (1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
            2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
            2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y))


@dataclass(frozen=True)
class Xf:
    """Transformação de similaridade: p → R·(s·p) + t."""
    R: Mat = I3
    t: Vec = (0.0, 0.0, 0.0)
    s: float = 1.0

    def apply(self, p: Vec) -> Vec:
        return add(mvec(self.R, scale(p, self.s)), self.t)

    def apply_dir(self, d: Vec) -> Vec:
        return mvec(self.R, d)

    def __mul__(self, o: "Xf") -> "Xf":
        """self ∘ o (aplica ``o`` primeiro)."""
        return Xf(mmul(self.R, o.R), add(mvec(self.R, scale(o.t, self.s)), self.t), self.s * o.s)

    def inverse(self) -> "Xf":
        Rt = transpose(self.R)
        inv_s = 1.0 / self.s
        return Xf(Rt, scale(mvec(Rt, self.t), -inv_s), inv_s)


@dataclass(frozen=True)
class Affine:
    """Transformação afim geral 3x4 (para a deformação de ajuste)."""
    M: Mat = I3
    t: Vec = (0.0, 0.0, 0.0)

    def apply(self, p: Vec) -> Vec:
        return add(mvec(self.M, p), self.t)

    def apply_dir(self, d: Vec) -> Vec:
        return mvec(self.M, d)


def mat4_to_affine(m: list[float]) -> Affine:
    """Matriz 4x4 do glTF (coluna a coluna) → Affine."""
    return Affine((m[0], m[4], m[8], m[1], m[5], m[9], m[2], m[6], m[10]), (m[12], m[13], m[14]))


def affine_mul(a: Affine, b: Affine) -> Affine:
    return Affine(mmul(a.M, b.M), add(mvec(a.M, b.t), a.t))


def inv3(m: Mat) -> Mat:
    d = det(m)
    if abs(d) < 1e-20:
        raise ZeroDivisionError("matriz singular")
    a, b, c, d_, e, f, g, h, i = m
    inv = (e * i - f * h, c * h - b * i, b * f - c * e,
           f * g - d_ * i, a * i - c * g, c * d_ - a * f,
           d_ * h - e * g, b * g - a * h, a * e - b * d_)
    return tuple(x / d for x in inv)
