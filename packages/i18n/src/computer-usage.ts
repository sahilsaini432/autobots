import { t } from "@lingui/core/macro";
import type { ComputerMode } from "@rakazo/contracts";

/** The computer a bot works on: its own, or the Space's Team Computer. */
export function computerLabel(mode: ComputerMode | undefined, name: string) {
  return mode === "dedicated" ? t`${name}’s computer` : t`Team Computer`;
}
