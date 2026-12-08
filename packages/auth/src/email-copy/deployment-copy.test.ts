import { rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, describe, expect, it } from "vitest";
import { CATALOGS } from "../email.js";
import type { EmailCopyReport } from "./deployment-copy.js";
import { emailCopyReader } from "./deployment-copy.js";
import { fakeEmailStrings, writeEmailCopyDir } from "./email-copy.test-support.js";
import { EMAIL_COPY_KEYS, EMAIL_LOCALES } from "./email-keys.js";
import { readCopyFile } from "./validate.js";

const dirs: string[] = [];
afterEach(() => {
  for (const dir of dirs.splice(0)) rmSync(dir, { recursive: true, force: true });
});

function copyDir(...args: Parameters<typeof writeEmailCopyDir>): string {
  const dir = writeEmailCopyDir(...args);
  dirs.push(dir);
  return dir;
}

/** A complete copy file: every language with the given strings. */
function everyLanguage(strings: Record<string, string>) {
  return Object.fromEntries(EMAIL_LOCALES.map((locale) => [locale, strings]));
}

function reader(dir: string | undefined) {
  const reports: EmailCopyReport[] = [];
  return { reports, copy: emailCopyReader(dir, (report) => reports.push(report)) };
}

const approved = fakeEmailStrings("plugin-approved");

describe("deployment email copy", () => {
  it.each([undefined, join(tmpdir(), "email-copy-absent")])(
    "turns an email off, and says so once, without copy at %s",
    (dir) => {
      const { copy, reports } = reader(dir);
      expect(copy.available("plugin-approved")).toBe(false);
      expect(copy.available("plugin-approved")).toBe(false);
      expect(() => copy.copy("plugin-approved", "en")("subject")).toThrow("no copy");
      expect(reports).toEqual([
        { email: "plugin-approved", off: "missing", problems: [expect.any(String)] },
      ]);
    },
  );

  it("sends an email whose English is complete, in its language, else that English", () => {
    const { copy, reports } = reader(
      copyDir({
        "plugin-approved": {
          ...everyLanguage(approved),
          de: fakeEmailStrings("plugin-approved", "Test de"),
        },
      }),
    );
    expect(copy.available("plugin-approved")).toBe(true);
    expect(copy.available("welcome")).toBe(false);
    expect(copy.copy("plugin-approved", "de")("thanks", { plugin_name: "X" })).toBe(
      "Test de thanks X",
    );
    expect(copy.copy("plugin-approved", "fr")("thanks", { plugin_name: "X" })).toBe(
      "Test thanks X",
    );
    expect(reports).toEqual([
      { email: "plugin-approved", problems: [] },
      { email: "welcome", off: "missing", problems: [expect.any(String)] },
    ]);
  });

  it("falls back to the file's English string by string and names each problem", () => {
    const { copy, reports } = reader(
      copyDir({
        "plugin-approved": {
          en: approved,
          de: { ...approved, subject: 3, thanks: "Test no name" },
        },
      }),
    );
    const de = copy.copy("plugin-approved", "de");
    expect(de("subject", { plugin_name: "Y" })).toBe("Test subject Y");
    expect(de("thanks", { plugin_name: "Y" })).toBe("Test thanks Y");
    expect(de("about")).toBe("Test about");
    expect(reports).toHaveLength(1);
    expect(reports[0]?.off).toBeUndefined();
    expect(reports[0]?.problems).toEqual(
      expect.arrayContaining([
        "plugin-approved.fr: missing",
        "plugin-approved.de.subject: not a non-empty string",
        "plugin-approved.de.thanks: placeholders none, expected plugin_name",
      ]),
    );
  });

  it.each([
    ["an English string is missing", { en: { ...approved, about: undefined } }],
    ["an English string has the wrong placeholders", { en: { ...approved, thanks: "Test" } }],
    ["the file has no English", { de: approved }],
    ["the file is not JSON", "{not json"],
  ])("turns an email off when %s", (_case, file) => {
    const { copy, reports } = reader(copyDir({ "plugin-approved": file }));
    expect(copy.available("plugin-approved")).toBe(false);
    expect(reports).toEqual([
      {
        email: "plugin-approved",
        off: "invalid",
        problems: expect.arrayContaining([expect.any(String)]),
      },
    ]);
  });

  it("lists copy this release does not use without failing", () => {
    const file = { ...everyLanguage(approved), "pt-br": approved };
    const read = readCopyFile(EMAIL_COPY_KEYS, EMAIL_LOCALES, "plugin-approved", file);
    expect(read.problems).toEqual([]);
    expect(read.complete).toBe(true);
    expect(read.unused).toEqual(["plugin-approved.pt-br: no such language"]);
    expect(readCopyFile(EMAIL_COPY_KEYS, EMAIL_LOCALES, "later", {}).unused).toEqual([
      "later: no such email",
    ]);
  });

  it("lists every language an email can be written in", () => {
    expect([...EMAIL_LOCALES].sort()).toEqual(["en", ...Object.keys(CATALOGS)].sort());
  });

  it("accepts fake strings for every key of every email as a complete file", () => {
    for (const id of Object.keys(EMAIL_COPY_KEYS) as (keyof typeof EMAIL_COPY_KEYS)[]) {
      const read = readCopyFile(
        EMAIL_COPY_KEYS,
        EMAIL_LOCALES,
        id,
        everyLanguage(fakeEmailStrings(id)),
      );
      expect(read.problems).toEqual([]);
      expect(read.complete).toBe(true);
    }
  });
});
