import { describe, expect, it, vi } from "vitest";
import { callIsRinging, phoneCallSettings, respondToIncomingCall } from "./call-request.js";

const NOW = Date.parse("2026-10-14T18:30:00Z");

describe("phone call server settings", () => {
  it("defaults to disabled", () => {
    expect(phoneCallSettings()).toEqual({ phoneCallsEnabled: false });
  });

  it("reads the worker settings with explicit opt-in", () => {
    expect(phoneCallSettings({ PHONE_CALLS_ENABLED: "true" })).toEqual({
      phoneCallsEnabled: true,
    });
    for (const value of ["TRUE", "1", "false", ""]) {
      expect(phoneCallSettings({ PHONE_CALLS_ENABLED: value }).phoneCallsEnabled).toBe(false);
    }
  });
});

describe("incoming call lifecycle", () => {
  it("uses one strict expiry boundary, including invalid timestamps", () => {
    expect(callIsRinging({ expiresAt: new Date(NOW).toISOString() }, NOW)).toBe(false);
    expect(callIsRinging({ expiresAt: "invalid" }, NOW)).toBe(false);
    expect(callIsRinging({ expiresAt: new Date(NOW + 1).toISOString() }, NOW)).toBe(true);
  });
  it("rejects stale actions before RPC and propagates authoritative server results", async () => {
    const send = vi.fn(async () => ({ opening: "Hello" }));
    await expect(
      respondToIncomingCall({ expiresAt: new Date(0).toISOString() }, send),
    ).rejects.toThrow();
    expect(send).not.toHaveBeenCalled();
    await expect(
      respondToIncomingCall({ expiresAt: new Date(Date.now() + 10000).toISOString() }, send),
    ).resolves.toEqual({ opening: "Hello" });
  });
});
