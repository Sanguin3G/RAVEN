import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, expect, it, vi } from "vitest";
import { AiSpendSettings } from "./AiSpendSettings";

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

afterEach(() => vi.restoreAllMocks());

it("shows this month's spend and saves a new limit", async () => {
  const user = userEvent.setup();
  const spend = { month: "2026-12", costUsd: 4.2, calls: 37, inputTokens: 1200000, outputTokens: 90000, monthlyLimitUsd: 5, limitReached: false };
  const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (_input, init) =>
    init?.method === "PUT" ? json({ ...spend, monthlyLimitUsd: 3, limitReached: true }) : json(spend));

  render(<AiSpendSettings />);

  expect(await screen.findByText("$4.20")).toBeInTheDocument();
  expect(screen.getByText(/of \$5\.00 limit · 37 model calls/)).toBeInTheDocument();
  const input = screen.getByLabelText("Monthly limit (USD)");
  await user.clear(input);
  await user.type(input, "3");
  await user.click(screen.getByRole("button", { name: "Save limit" }));

  await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("The limit is reached"));
  const put = fetchMock.mock.calls.find(([, init]) => init?.method === "PUT");
  expect(JSON.parse(String(put?.[1]?.body))).toEqual({ monthlyLimitUsd: 3 });
});

it("clears the limit when the field is empty", async () => {
  const user = userEvent.setup();
  const spend = { month: "2026-12", costUsd: 0, calls: 0, inputTokens: 0, outputTokens: 0, monthlyLimitUsd: 5, limitReached: false };
  const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (_input, init) =>
    init?.method === "PUT" ? json({ ...spend, monthlyLimitUsd: null }) : json(spend));

  render(<AiSpendSettings />);
  await user.clear(await screen.findByDisplayValue("5"));
  await user.click(screen.getByRole("button", { name: "Save limit" }));

  expect(await screen.findByText(/no limit set/)).toBeInTheDocument();
  const put = fetchMock.mock.calls.find(([, init]) => init?.method === "PUT");
  expect(JSON.parse(String(put?.[1]?.body))).toEqual({ monthlyLimitUsd: null });
});
