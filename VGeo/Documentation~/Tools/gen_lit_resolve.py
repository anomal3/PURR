"""Refreshes the Properties block of Runtime/Resources/VGeo/VgLitResolve.shader from HDRP/Lit.

Usage: python gen_lit_resolve.py <path to com.unity.render-pipelines.high-definition>

The resolve twin material is created with Material.CopyPropertiesFromMaterial(sourceLitMaterial),
so its shader must declare the same properties as the installed HDRP/Lit.
"""
import os
import sys


def properties_block(text):
    start = text.index("    Properties")
    brace = text.index("{", start)
    depth = 0
    for i in range(brace, len(text)):
        if text[i] == "{":
            depth += 1
        elif text[i] == "}":
            depth -= 1
            if depth == 0:
                return start, i + 1
    raise ValueError("unbalanced Properties block")


def main():
    hdrp = sys.argv[1]
    lit = open(os.path.join(hdrp, "Runtime", "Material", "Lit", "Lit.shader"), encoding="utf-8").read()
    target = os.path.join(os.path.dirname(__file__), "..", "..", "Runtime", "Resources", "VGeo", "VgLitResolve.shader")
    resolve = open(target, encoding="utf-8").read()
    ls, le = properties_block(lit)
    rs, re_ = properties_block(resolve)
    with open(target, "w", encoding="utf-8", newline="\n") as f:
        f.write(resolve[:rs] + lit[ls:le] + resolve[re_:])


if __name__ == "__main__":
    main()
