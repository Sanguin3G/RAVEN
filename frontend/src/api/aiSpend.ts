import { request } from "./client";

/** Estimated Gemini spend for the current UTC month, from token counts and list prices. */
export interface AiSpend {
  month: string;
  costUsd: number;
  calls: number;
  inputTokens: number;
  outputTokens: number;
  monthlyLimitUsd: number | null;
  limitReached: boolean;
}

export function getAiSpend() {
  return request<AiSpend>("/api/ai/spend");
}

export function setAiSpendLimit(monthlyLimitUsd: number | null) {
  return request<AiSpend>("/api/ai/spend/limit", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ monthlyLimitUsd }),
  });
}
