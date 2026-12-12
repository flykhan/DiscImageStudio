#!/usr/bin/env python3
"""Generate bash and zsh completions for the disc-image-studio CLI from `describe` JSON.

Usage:
  gen-completions.py catalog.json bash > _disc-image-studio.bash
  gen-completions.py catalog.json zsh  > _disc-image-studio
"""

import json
import sys


def bash_completion(program: str, catalog) -> str:
    commands = [c["Name"] for m in catalog["Modules"] for c in m["Commands"]]
    cmd_list = " ".join(commands)
    case_lines = []
    for module in catalog["Modules"]:
        for command in module["Commands"]:
            opts = " ".join("--" + o["Name"] for o in command["Options"])
            case_lines.append(f'        {command["Name"]}) opts="{opts} --help" ;;')
    return f"""# bash completion for {program} — generated from `disc-image-studio describe`
_disc_image_studio() {{
    local cur prev commands cmd opts
    COMPREPLY=()
    cur="${{COMP_WORDS[COMP_CWORD]}}"
    prev="${{COMP_WORDS[COMP_CWORD-1]}}"
    commands="{cmd_list}"
    cmd=""
    for ((i = 1; i < COMP_CWORD; i++)); do
        case " $commands " in
            *" ${{COMP_WORDS[i]}} "*) cmd="${{COMP_WORDS[i]}}"; break ;;
        esac
    done

    if [[ $cur == -* ]]; then
        opts="--help"
        case "$cmd" in
{chr(10).join(case_lines)}
        esac
        COMPREPLY=($(compgen -W "$opts" -- "$cur"))
        return 0
    fi

    if [[ $COMP_CWORD -eq 1 ]]; then
        COMPREPLY=($(compgen -W "help describe version $commands" -- "$cur"))
        return 0
    fi

    case "$prev" in
        --data-dir|--files|--work-dir)
            COMPREPLY=($(compgen -d -- "$cur")) ;;
        *)
            _filedir ;;
    esac
    return 0
}}
complete -F _disc_image_studio {program} disc-image-studio
"""


def zsh_completion(program: str, catalog) -> str:
    lines = [
        f"#compdef {program}",
        f"# zsh completion for {program} — generated from `disc-image-studio describe`",
        "",
        "_disc_image_studio() {",
        "    local -a commands",
        "    commands=(",
    ]
    for module in catalog["Modules"]:
        for command in module["Commands"]:
            desc = (command["DisplayName"] + " — " + command["Description"]).replace("'", "’")
            lines.append(f"        '{command['Name']}:{desc}'")
    lines += [
        "        'help:show command list or one command\\'s options'",
        "        'describe:dump the command catalog as JSON'",
        "        'version:print the CLI version'",
        "    )",
        "",
        "    if (( CURRENT == 2 )); then",
        "        _describe -t commands 'disc-image-studio command' commands",
        "        return",
        "    fi",
        "",
        "    local -A opts",
        "    opts=(",
    ]
    for module in catalog["Modules"]:
        for command in module["Commands"]:
            pairs = " ".join(
                f"--{o['Name']}[{o['DisplayName']}]" for o in command["Options"]
            )
            lines.append(f"        '{command['Name']}' '{pairs}'")
    lines += [
        "    )",
        "    local cmd=",
        "    for (( i = 2; i < CURRENT; i++ )); do",
        "        [[ -n ${opts[$words[i]]+x} ]] && cmd=$words[i] && break",
        "    done",
        "    if [[ -n $cmd ]]; then",
        "        _arguments -S \"${(@s: :)^opts[$cmd]}\" '*:file:_files'",
        "    else",
        "        _files",
        "    fi",
        "}",
        "",
        "_disc_image_studio \"$@\"",
    ]
    return "\n".join(lines) + "\n"


def main() -> None:
    catalog = json.load(open(sys.argv[1], encoding="utf-8"))
    shell = sys.argv[2] if len(sys.argv) > 2 else "bash"
    program = catalog.get("Program", "disc-image-studio")
    commands = [c["Name"] for m in catalog["Modules"] for c in m["Commands"]]
    if shell == "bash":
        sys.stdout.write(bash_completion(program, catalog))
    elif shell == "zsh":
        sys.stdout.write(zsh_completion(program, catalog))
    else:
        raise SystemExit(f"unknown shell: {shell}")


if __name__ == "__main__":
    main()
