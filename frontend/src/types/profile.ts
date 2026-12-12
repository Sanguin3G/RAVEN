import type { SourceDocument } from "./research";
import type { CompanyLegalStatus } from "../utils/profileVerification";

export interface ProfileEvidence {
  id: string;
  fieldPath: string;
  sourceDocumentIds: string[];
  /** Verbatim excerpt the server confirmed in the cited source; absent on older profiles. */
  quote?: string | null;
}

export interface CompanyProfileCandidate {
  id: string;
  companyId: string;
  researchRunId: string;
  generatedAt: string;
  aiProvider?: string | null;
  aiModel?: string | null;
  displayName?: string | null;
  legalName?: string | null;
  website?: string | null;
  country?: string | null;
  headquarters?: string | null;
  registrationNumberOrTaxId?: string | null;
  foundedYear?: number | null;
  primaryIndustry?: string | null;
  secondaryIndustries: string[];
  companySize?: string | null;
  employeeCount?: number | null;
  employeeCountRange?: string | null;
  summary?: string | null;
  productsServices: Array<{ name: string; type?: string | null; description?: string | null }>;
  markets: Array<{ name: string; type?: string | null }>;
  leadership: Array<{ name: string; title?: string | null }>;
  locations: Array<{ name?: string | null; address?: string | null; country?: string | null; type?: string | null }>;
  publicLinks: Array<{ url: string; kind?: string | null; label?: string | null }>;
  legalStatus?: CompanyLegalStatus | null;
  legalStatusDetail?: string | null;
  legalStatusAsOf?: string | null;
  evidence: ProfileEvidence[];
  validationWarnings: string[];
}

export interface CompanyProfileVersion extends CompanyProfileCandidate {
  version: number;
  confirmedAt: string;
}

export interface ProfileGenerationResponse {
  candidate?: CompanyProfileCandidate | null;
  warnings: string[];
  provider: string;
  model: string;
  promptTemplateVersion: string;
  durationMs: number;
  failure?: { code: string; message: string; retryable?: boolean } | null;
}

export type ProfileEvidenceSource = Pick<SourceDocument, "id" | "url" | "title" | "sourceDomain" | "sourceKind" | "iconUrl" | "contentPreview" | "retrievedAt" | "crawlerProvider">;
