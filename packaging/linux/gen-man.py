#!/usr/bin/env python3
"""Generate a roff man page for the disc-image-studio CLI from `describe` JSON.

Usage: gen-man.py catalog.json > disc-image-studio.1
"""

import json
import sys


def esc(text: str) -> str:
    return str(text).replace("\\", r"\e").replace("-", r"\-")


def placeholder(value_type: str, choices) -> str:
    base = {
        "InputFile": "file",
        "OutputFile": "file",
        "InputFolder": "dir",
        "Integer": "int",
        "Decimal": "number",
        "Boolean": "true|false",
    }.get(value_type)
    if base:
        return base
    if choices:
        return "|".join(choices)
    return "text"


def option_line(option) -> str:
    return f"\\-\\-{esc(option['Name'])} <{placeholder(option['ValueType'], option.get('Choices') or [])}>"


def option_notes(option) -> str:
    marks = []
    if option["Required"]:
        marks.append("required")
    if option.get("DefaultValue"):
        marks.append("default: " + esc(option["DefaultValue"]))
    if option.get("Unit"):
        marks.append(esc(option["Unit"]))
    return f" [{'; '.join(marks)}]" if marks else ""


def main() -> None:
    catalog = json.load(open(sys.argv[1], encoding="utf-8"))
    version = catalog.get("Version", "")
    program = catalog.get("Program", "disc-image-studio")

    out = []
    add = out.append
    add(f'.TH DISC-IMAGE-STUDIO 1 "" "disc-image-studio {version}" "Disc Image Studio"')
    add(".SH NAME")
    add("disc-image-studio \\- generate optically visible images for CD, DVD and Blu-ray discs")
    add(".SH SYNOPSIS")
    add(".B disc-image-studio")
    add('.IR command " [options]"')
    add(".br")
    add(".B disc-image-studio help")
    add(".IR command")
    add(".br")
    add(".B disc-image-studio-web serve")
    add('.RB "[ " \\fI--port N\\fP " ] [ " \\fI--work DIR\\fP " ] [ " \\fI--no-browser\\fP " ]"')
    add(".SH DESCRIPTION")
    add("Disc Image Studio writes ordinary data to an optical disc so that the reflected light")
    add("forms a visible picture on the read/write side of the disc. This CLI is the experimental")
    add("offline image generator for Linux and macOS: it turns a picture into WAV+CUE, RAW, ISO")
    add("or sector-accurate disc images. Writing generated media uses standard burners: the")
    add("packaged \\fBdisc-burn\\fP(1) helper wraps \\fBwodim\\fP(1), \\fBcdrdao\\fP(1) and")
    add("\\fBgrowisofs\\fP(8); the CLI itself never touches the drive.")
    add(".RS")
    add("Every option takes a value as \\fB\\-\\-name\\fP \\fIvalue\\fP (or \\fB\\-\\-name=\\fIvalue\\fP);")
    add("booleans take \\fItrue\\fP or \\fIfalse\\fP. The \\fBhelp\\fR utility below prints the")
    add("full option list of any command.")
    add(".RE")
    add(".SH COMMANDS")
    for module in catalog["Modules"]:
        add(f'.SS {esc(module["DisplayName"])} \\- {esc(module["Description"])}')
        for command in module["Commands"]:
            add(".TP")
            add(f".B {esc(command['Name'])}")
            add(esc(command["DisplayName"]) + ". " + esc(command["Description"]))
            required = [option_line(o) for o in command["Options"] if o["Required"]]
            add(".RS")
            add(".nf")
            add(f"{esc(command['Name'])} " + " ".join(required + ["[options]"]) if required
                else f"{esc(command['Name'])} [options]")
            add(".fi")
            add(".RE")
            if command["Options"]:
                add(".sp")
                add("Options:")
                for option in command["Options"]:
                    add(".TP 30")
                    add(".B " + option_line(option))
                    add(esc(option["DisplayName"]) + option_notes(option))
    add(".SH UTILITY COMMANDS")
    add(".TP 12")
    add(".B help")
    add("Without arguments, prints the command list.")
    add(".TP")
    add(".B help \\fIcommand\\fP")
    add("Prints one command's options with defaults, units and choices.")
    add(".TP")
    add(".B describe")
    add("Dumps the command catalog as JSON (packaging hook for man pages and completions).")
    add(".TP")
    add(".B version")
    add("Prints the CLI version.")
    add(".SH EXAMPLES")
    add(".nf")
    add(f"{program} help cd-generate")
    add(f"{program} cd-preview-warp --input art.png --output warp.png \\")
    add("    --r0 24.5 --r1 56.8")
    add(f"{program} cd-generate --input art.png --output track.wav")
    add("disc-burn audio track.cue --device /dev/sr0 --simulate")
    add(f"{program} solve --image art.png --iso-output dvd.iso")
    add("disc-burn dvd dvd.iso")
    add(".fi")
    add(".SH CALIBRATION")
    add("Reflectivity and laser tracking differ per disc batch and drive. Burn a sacrificial")
    add("test disc, photograph it, and tune the geometry options (inner/outer radius, sector")
    add("count, pitch coefficients) before engraving the final disc; see the calibration")
    add("tutorial in the project documentation. Repeated calibration sharply improves line placement.")
    add(".SH WEB UI")
    add('The package also ships \\fBdisc-image-studio-web\\fP (subcommand \\fBserve\\fP), a local web')
    add("console that binds 127.0.0.1 only. Running")
    add(".nf")
    add("    disc-image-studio-web serve")
    add(".fi")
    add("opens a browser at http://127.0.0.1:5178/ with catalog-driven forms for every")
    add("command above, image upload, warp preview, job queue with live logs, a workspace")
    add("file browser and a burn tab that drives")
    add(".BR disc-burn (1).")
    add("Uploads and generated files live under the workspace directory")
    add('(default ~/.local/share/disc-image-studio-web; override with \\fB--work\\fP).')
    add("Generation runs in-process; nothing is sent over the network beyond localhost.")
    add(".SH NOTES")
    add("CD-R media is write-once: a failed engraving discards the media. CD-RW can be reused")
    add("in theory but has weak reflectivity, low contrast, and the tools offer no full erase.")
    add(".SH " + esc("SEE ALSO"))
    add(".BR disc-burn (1), " + ".BR wodim (1), " + ".BR cdrdao (1), " + ".BR growisofs (8)")
    add("https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio")
    sys.stdout.write("\n".join(out) + "\n")


if __name__ == "__main__":
    main()
