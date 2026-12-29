# Login shells source /etc/profile, and Debian replaces PATH for non-root users
# before this directory runs. That drops ~/.local/bin even when the supervisor
# put it first. The persistent home is a volume, so /etc/skel/.profile never
# shows up there. Restore the sandbox home bin for every login shell, including
# the agent shell (`bash -lc`).
if [ -n "${HOME:-}" ]; then
  autobots_local_bin="${HOME}/.local/bin"
  case ":${PATH:-}:" in
    *":${autobots_local_bin}:"*) ;;
    *) PATH="${autobots_local_bin}${PATH:+:$PATH}" ;;
  esac
  export PATH
  unset autobots_local_bin
fi
# `dotnet tool install -g` writes to ~/.dotnet/tools. Add it last, so a tool cannot
# hide a system program.
if [ -n "${HOME:-}" ]; then
  case ":${PATH:-}:" in
    *":${HOME}/.dotnet/tools:"*) ;;
    *) PATH="${PATH:+$PATH:}${HOME}/.dotnet/tools" ;;
  esac
  export PATH
fi
