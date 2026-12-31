export interface Status {
  commits: number;
  /** Set by the .NET backend; the other one does not offer these analyses. */
  hiddenCoupling?: boolean;
  bugfixHotspots?: boolean;
  /** False if the backend cannot take an X-Ray of a file, like the .NET one. */
  xRay?: boolean;
  /** Says that a shallow clone lacks earlier changes. Only from the .NET backend. */
  note?: string | null;
}

export const initStatus: Status = {
  commits: 0,
};
