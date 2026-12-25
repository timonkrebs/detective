export interface Status {
  commits: number;
  /** Set by the .NET backend; the other one does not offer this analysis. */
  hiddenCoupling?: boolean;
}

export const initStatus: Status = {
  commits: 0,
};
