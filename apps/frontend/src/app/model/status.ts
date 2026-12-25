export interface Status {
  commits: number;
  /** Set by the .NET backend; the other one does not offer these analyses. */
  hiddenCoupling?: boolean;
  bugfixHotspots?: boolean;
}

export const initStatus: Status = {
  commits: 0,
};
