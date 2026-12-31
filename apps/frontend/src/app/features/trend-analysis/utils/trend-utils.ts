import { FileTrend } from '../../../model/trend-analysis-result';

interface FileState {
  complexity: number;
  lines: number;
}

/**
 * Aggregates trend data from multiple files into a single trend
 * Calculates total complexity and size after each commit. Most files were not
 * part of it, but they are still there, as they were before. An average would
 * fall with every small file that is added, although nothing became simpler.
 */
export function aggregateTrendData(files: FileTrend[]) {
  const complexityTrend: {
    commit: string;
    date: string;
    complexity: number;
  }[] = [];
  const sizeTrend: { commit: string; date: string; lines: number }[] = [];

  const states = new Map<FileTrend, FileState>();
  let totalComplexity = 0;
  let totalLines = 0;

  const update = (file: FileTrend, state: FileState) => {
    const before = states.get(file) ?? { complexity: 0, lines: 0 };
    totalComplexity += state.complexity - before.complexity;
    totalLines += state.lines - before.lines;
    states.set(file, state);
  };

  for (const file of files) {
    const state = getInitialState(file);
    if (state) update(file, state);
  }

  const changes = files
    .flatMap((file) =>
      file.complexityTrend.map(({ commit, date, number }, i) => ({
        file,
        commit,
        date,
        // Commits can share a date, and not every clock is right
        position: number ?? Date.parse(date),
        state: getState(file, i),
      }))
    )
    .sort((a, b) => a.position - b.position);

  const addPoint = (commit: string, date: string) => {
    complexityTrend.push({ commit, date, complexity: totalComplexity });
    sizeTrend.push({ commit, date, lines: totalLines });
  };

  const [first] = changes;
  // Nothing else shows what was there before the first new file
  if (first?.file.isNew && totalLines) {
    addPoint('start', first.date);
  }
  changes.forEach(({ file, commit, date, position, state }, i) => {
    update(file, state);
    if (changes[i + 1]?.position === position) return; // the commit changed more files
    addPoint(commit, date);
  });

  return { complexityTrend, sizeTrend };
}

/** What a file is like today; its averages include all earlier versions. */
export function getLatestState(file: FileTrend): FileState {
  return file.complexityTrend.length
    ? getState(file, file.complexityTrend.length - 1)
    : { complexity: file.averageComplexity, lines: file.averageSize };
}

/** What a file was like before all commits, unless one of them added it. */
function getInitialState(file: FileTrend): FileState | undefined {
  if (file.complexityTrend.length) {
    return isAdded(file) ? undefined : getState(file, 0);
  }
  // The TypeScript backend knows nothing about files that did not change
  return file.averageSize ? getLatestState(file) : undefined;
}

/** The total number of lines includes the empty one after the last line break. */
function isAdded({ isNew, commits: [first] }: FileTrend): boolean {
  return (
    isNew ??
    (first?.linesRemoved === 0 && first.linesAdded >= first.totalLines - 1)
  );
}

function getState(file: FileTrend, index: number): FileState {
  return {
    complexity: file.complexityTrend[index].complexity ?? 0,
    lines: file.sizeTrend[index]?.lines ?? 0,
  };
}
