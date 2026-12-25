/** ふだんの待ち時間の上限（秒）。 */
const LIMIT = 20;
/**
 * 顔や手を初めて見つけたときは、その場で GPU の準備（シェーダーの作成）が行われ、混んだ PC や遅い端末では何十秒もかかることがある。
 * 一度うまくいくまでは長く待つ。
 */
const FIRST_LIMIT = 90;
/** スリープや裏のタブで映像が止まっていた時間は、待った時間に数えない。 */
const MAX_STEP = 0.25;

/** 認識の返事を待っている時間を数え、遅いだけなのか、止まったのかを見分ける。 */
export class Patience {
  waited = 0;
  private warm = false;
  private last = 0;

  sent(time: number): void {
    this.waited = 0;
    this.last = time;
  }

  answered(found: boolean): void {
    this.waited = 0;
    if (found) this.warm = true;
  }

  /** 返事を待っている間、映像が届くたびに呼ぶ。止まったとみなすなら true。 */
  expired(time: number): boolean {
    this.waited += Math.min(MAX_STEP, Math.max(0, time - this.last) / 1000);
    this.last = time;
    return this.waited > (this.warm ? LIMIT : FIRST_LIMIT);
  }
}
