/** 最初から入っているモデル。どちらも VRM Public License 1.0 で、再配布が許可されている。 */
export interface Sample {
  id: string;
  file: string;
  bytes: number;
  name: string;
  copyright: string;
  source: string;
}

const SOURCE = 'https://github.com/vrm-c/vrm-specification/tree/master/samples';

export const SAMPLES: readonly Sample[] = [
  { id: 'twist', file: 'avatars/VRM1_Constraint_Twist_Sample.vrm', bytes: 10_776_032, name: 'VRM1 Constraint Twist Sample',
    copyright: '© 2022 pixiv Inc.', source: `${SOURCE}/VRM1_Constraint_Twist_Sample` },
  { id: 'seed', file: 'avatars/Seed-san.vrm', bytes: 10_917_800, name: 'Seed-san', copyright: '© VirtualCast, Inc.', source: `${SOURCE}/Seed-san` },
];
