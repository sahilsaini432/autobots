/** Server settings shared by the API and worker. Calls require an explicit opt-in. */
export function phoneCallSettings(source: Record<string, string | undefined> = {}) {
  return { phoneCallsEnabled: source.PHONE_CALLS_ENABLED === "true" };
}

/**
 * The Exact client still offers a ringing call it reads from a bot; these two helpers keep it
 * from answering one that has rung out. The server no longer rings users.
 */
export function callIsRinging(call: { expiresAt: string }, now = Date.now()): boolean {
  return Date.parse(call.expiresAt) > now;
}

export const CALL_NOT_RINGING_ERROR = "This call is no longer ringing.";

export async function respondToIncomingCall<T>(
  call: { expiresAt: string },
  respond: () => Promise<T>,
): Promise<T> {
  if (!callIsRinging(call)) throw new Error(CALL_NOT_RINGING_ERROR);
  return respond();
}
