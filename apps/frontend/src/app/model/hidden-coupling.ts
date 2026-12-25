/** Two files that keep changing together although neither uses the other. */
export interface HiddenCoupling {
  fileA: string;
  fileB: string;
  /** Commits that changed both files. */
  together: number;
  /** Commits that changed at least one of them. */
  commits: number;
  percent: number;
}
