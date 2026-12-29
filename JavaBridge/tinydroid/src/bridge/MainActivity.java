package bridge;

import android.app.Activity;
import android.os.Bundle;

/** 无界面入口：启动即拉起桥，屏幕保持黑屏即可。 */
public class MainActivity extends Activity {

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        AndroidMain.start(this, 19600);
    }
}
