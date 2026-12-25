/** A file in which bugs were fixed again and again. */
export interface BugfixHotspot {
  fileName: string;
  /** All commits that changed the file. */
  commits: number;
  /** Those of them that fixed a bug, the latest first. */
  fixes: Bugfix[];
  percent: number;
}

export interface Bugfix {
  date: string;
  /** The subject of the commit. */
  message: string;
}
