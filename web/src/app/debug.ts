import type { App } from './app';

/** ?debug を付けて開いたときだけ、自動の動作確認が読む状態を window に出す。 */
export function exposeState(app: App): void {
  const read = (): object => {
    const p = app.body.pose, rig = app.avatar?.body;
    const arm = (side: 'left' | 'right'): object => ({
      weight: p[side].weight, elbow: p[side].elbowWeight, hand: p[side].handWeight, finger: p[side].fingerWeight, curl: Array.from(p[side].curl),
      avatarWrist: rig ? [rig[side].wrist.x, rig[side].wrist.y] : [0, 0],
    });
    return {
      camera: { active: app.camera.active, problem: app.camera.problem, fps: app.camera.fps, width: app.camera.video.videoWidth, height: app.camera.video.videoHeight },
      mic: { active: app.mic.active, problem: app.mic.problem, suspended: app.mic.suspended, level: app.lipSync.analyzer.level,
        vowels: Array.from(app.lipSync.analyzer.probabilities) },
      view: { zoom: app.settings.viewZoom, height: app.settings.viewHeight, x: app.settings.viewOffsetX },
      engine: app.engineState, onCpu: app.onCpu, prepared: app.prepared, level: app.governor.level,
      fps: { render: app.renderRate.fps, face: app.faceRate.fps, body: app.bodyRate.fps }, ms: { face: app.lastFace?.processMs ?? 0, body: app.bodyMs },
      stats: app.stats.summarize(), tracking: app.face.tracking, lost: app.face.lostSeconds, bodyFound: app.body.bodyFound,
      raw: app.face.last, pose: { ...app.pose }, torso: { weight: p.torsoWeight, roll: p.roll, pitch: p.pitch, yaw: p.yaw, shrug: p.shrug },
      left: arm('left'), right: arm('right'), clearance: rig?.minClearance, armSpeed: rig?.maxAngularSpeed,
      head: app.avatar?.headAngles(), mouth: Array.from(app.lipSync.weights),
      avatar: app.avatar ? { title: app.avatar.title, version: app.avatar.version, addedColliders: app.avatar.addedColliders,
        blink: app.avatar.expressionValue('blinkLeft') } : null,
      avatarLoad: { ...app.avatarLoad }, calibrated: app.settings.calibration.valid,
    };
  };
  Object.assign(window, { vtuber: { app, read } });
}
