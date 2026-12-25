import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, Subject } from 'rxjs';

import { ConfigService } from '../../data/config.service';
import { FolderService } from '../../data/folder.service';
import { Config } from '../../model/config';
import { Folder } from '../../model/folder';

import { FilterTreeComponent } from './filter-tree.component';

describe('FilterTreeComponent', () => {
  let fixture: ComponentFixture<FilterTreeComponent>;
  let saved: string[];

  function setup(...scopes: string[]) {
    const folders = new Subject<Folder[]>();
    TestBed.configureTestingModule({
      imports: [FilterTreeComponent],
      providers: [
        { provide: FolderService, useValue: { load: () => folders } },
        {
          provide: ConfigService,
          useValue: {
            load: () => of({ scopes }),
            save: (config: Config) => {
              saved = [...config.scopes].sort();
              return of(undefined);
            },
          },
        },
      ],
    });
    fixture = TestBed.createComponent(FilterTreeComponent);
    fixture.detectChanges();
    folders.next(
      toFolders({
        Api: { Controllers: {} },
        Web: { src: { app: { orders: {}, users: {} } } },
      })
    );
    fixture.detectChanges();
  }

  function click(name: string): string[] {
    const elements = fixture.nativeElement.querySelectorAll('mat-checkbox');
    const checkbox = [...elements].find((e) => e.textContent.trim() === name);
    checkbox.querySelector('input').click();
    fixture.detectChanges();
    return saved;
  }

  it('selects a folder instead of the ones around it or in it', () => {
    setup('Api', 'Web/src/app/orders', 'Web/src/app/users');

    expect(click('src')).toEqual(['Api', 'Web/src']);
    expect(click('users')).toEqual(['Api', 'Web/src/app/users']);
    expect(click('users')).toEqual(['Api']);
  });

  it.each([
    ['Web', 'Web/src/app/orders', 'Web/src/app/users'],
    ['Web', 'Web/src/app/orders'],
  ])('selects the same modules after switching one off and on', (...scopes) => {
    setup(...scopes);

    for (const scope of scopes) {
      const name = scope.split('/').pop() ?? '';
      expect(click(name)).toEqual(scopes.filter((other) => other !== scope));
      expect(click(name)).toEqual(scopes);
    }
  });

  it('leaves the focus where it is when the folders arrive', async () => {
    const field = document.body.appendChild(document.createElement('input'));
    field.focus();

    setup('Api');
    await new Promise((resolve) => setTimeout(resolve));

    expect(document.activeElement).toBe(field);
    field.remove();
  });

  it('keeps the module around a folder that replaces others', () => {
    setup('Web', 'Web/src/app/orders', 'Web/src/app/users');

    expect(click('app')).toEqual(['Web', 'Web/src/app']);
    expect(click('app')).toEqual(['Web']);
  });
});

type Tree = { [name: string]: Tree };

function toFolders(tree: Tree, parent = ''): Folder[] {
  return Object.entries(tree).map(([name, children]) => {
    const path = parent + name;
    return { name, path, folders: toFolders(children, path + '/') };
  });
}
