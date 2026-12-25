import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of } from 'rxjs';

import { StatusService } from '../data/status.service';
import { Status } from '../model/status';

import { ensureHiddenCoupling } from './hidden-coupling.guard';

@Component({ standalone: true, template: '' })
class PageComponent {}

describe('ensureHiddenCoupling', () => {
  it.each<[string, Status, string]>([
    ['.NET', { commits: 1, hiddenCoupling: true }, '/hidden-coupling'],
    ['original', { commits: 1 }, '/graph'],
  ])('leads to a page the %s backend offers', async (_, status, url) => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'graph', component: PageComponent },
          {
            path: 'hidden-coupling',
            canActivate: [ensureHiddenCoupling],
            component: PageComponent,
          },
        ]),
        {
          provide: StatusService,
          useValue: { loadStatus: () => of(status) },
        },
      ],
    });
    const router = TestBed.inject(Router);

    await router.navigateByUrl('/hidden-coupling');

    expect(router.url).toBe(url);
  });
});
