import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';

import { StatusStore } from '../../data/status.store';
import { XRayDialogComponent } from '../trend-analysis/x-ray/x-ray-dialog.component';

import { HotspotCityComponent } from './hotspot-city.component';
import { HotspotCityStore } from './hotspot-city.store';

// Jest cannot load three.js
jest.mock('./city3d.component', () => ({ City3DComponent: class {} }));

describe('HotspotCityComponent', () => {
  it.each([
    [true, [XRayDialogComponent]],
    [false, []],
  ])('opens the X-Ray of a file if there is one: %s', (xRay, opened) => {
    const open = jest.fn();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        HotspotCityStore,
        { provide: MatDialog, useValue: { open } },
        {
          provide: StatusStore,
          useValue: { commits: signal(1), xRay: signal(xRay) },
        },
      ],
    });
    const city = TestBed.runInInjectionContext(
      () => new HotspotCityComponent()
    );

    city.onBuildingClick({
      kind: 'file',
      filePath: 'Core/Context.cs',
      folder: 'Core',
      complexity: 56,
      commits: 15,
      changedLines: 1002,
      score: 840,
    });

    expect(open.mock.calls.map(([component]) => component)).toEqual(opened);
  });
});
