export function containsAllWords(text: string, words: string): boolean {
  const lowerCaseText = text.toLowerCase();
  return words
    .toLowerCase()
    .split(' ')
    .every((word) => lowerCaseText.includes(word));
}
