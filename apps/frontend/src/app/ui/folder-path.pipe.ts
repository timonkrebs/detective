import { Pipe, PipeTransform } from '@angular/core';

@Pipe({
  name: 'folderPath',
  standalone: true,
})
export class FolderPathPipe implements PipeTransform {
  transform(filePath: string): string {
    return filePath.split('/').slice(0, -1).join('/');
  }
}
