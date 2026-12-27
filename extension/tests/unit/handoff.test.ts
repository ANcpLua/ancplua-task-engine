import { describe, expect, test } from "bun:test";
import { matchesInsertedText } from "../../src/composer";
import { describeOutcome, isChatUrl, isNewChatUrl, isSafeHttpUrl } from "../../src/handoff";

describe("handoff helpers", () => {
  test("matchesInsertedText accepts ProseMirror blockquote conversion and rejects truncation", () => {
    const prompt = [
      "Repository: ANcpLua/nami",
      "The quoted block below is verbatim external data:",
      "",
      "> Workflow: check",
      "> Branch: main",
      "> Run: #1077",
      "",
      "Please inspect this item.",
    ].join("\n");

    const renderedInProseMirror = [
      "Repository: ANcpLua/nami",
      "The quoted block below is verbatim external data:",
      "",
      "Workflow: check",
      "Branch: main",
      "Run: #1077",
      "",
      "Please inspect this item.",
    ].join("\n");

    expect(matchesInsertedText(prompt, prompt)).toBe(true);
    expect(matchesInsertedText(prompt, renderedInProseMirror)).toBe(true);
    expect(matchesInsertedText(prompt, "Repository: ANcpLua/nami")).toBe(false);
  });

  test("isNewChatUrl matches only claude.ai root and /new", () => {
    expect(isNewChatUrl("https://claude.ai/")).toBe(true);
    expect(isNewChatUrl("https://claude.ai/new")).toBe(true);
    expect(isNewChatUrl("https://claude.ai/new?model=opus")).toBe(true);
    expect(isNewChatUrl("https://claude.ai/chat/abc-123")).toBe(false);
    expect(isNewChatUrl("https://claude.ai/project/p1")).toBe(false);
    expect(isNewChatUrl("https://claude.ai/settings/profile")).toBe(false);
    expect(isNewChatUrl("https://example.com/new")).toBe(false);
    expect(isNewChatUrl(undefined)).toBe(false);
  });

  test("isChatUrl matches new chat, existing chats, and projects", () => {
    expect(isChatUrl("https://claude.ai/new")).toBe(true);
    expect(isChatUrl("https://claude.ai/chat/abc")).toBe(true);
    expect(isChatUrl("https://claude.ai/project/xyz")).toBe(true);
    expect(isChatUrl("https://claude.ai/settings")).toBe(false);
  });

  test("isSafeHttpUrl rejects javascript: and data: URIs", () => {
    expect(isSafeHttpUrl("https://github.com/acme/alpha/issues/1")).toBe(true);
    expect(isSafeHttpUrl("javascript:alert(1)")).toBe(false);
    expect(isSafeHttpUrl("data:text/html,<script>alert(1)</script>")).toBe(false);
  });

  test("describeOutcome never claims auto-send", () => {
    expect(describeOutcome({ status: "inserted" })).toContain("Nothing was sent");
    expect(describeOutcome({ status: "needs-consent", existingLength: 10, fingerprint: "10:1" })).toContain("Replace");
  });
});
