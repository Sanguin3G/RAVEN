import { request } from "./client";
import type { CompanyLegalStatus } from "../utils/profileVerification";

/** What the newest stored registry or business-directory page says, re-read on every request. */
export interface RegistrySnapshot {
  status: CompanyLegalStatus;
  statusDetail?: string | null;
  legalName?: string | null;
  taxId?: string | null;
  address?: string | null;
  activityStartDate?: string | null;
  retrievedAt: string;
  sourceDocumentId: string;
  sourceUrl: string;
  sourceKind: string;
}

export type VerificationOutcome = "Unknown" | "Pass" | "Warn" | "Fail";

/** One rule-based check; the server computes it without a model. */
export interface VerificationCheck {
  key: string;
  label: string;
  outcome: VerificationOutcome;
  detail: string;
  sourceUrl?: string | null;
}

export interface CompanyVerification {
  registry?: RegistrySnapshot | null;
  checks?: VerificationCheck[];
  checkedAt?: string;
}

export function getCompanyVerification(companyId: string) {
  return request<CompanyVerification>(`/api/companies/${companyId}/verification`);
}
