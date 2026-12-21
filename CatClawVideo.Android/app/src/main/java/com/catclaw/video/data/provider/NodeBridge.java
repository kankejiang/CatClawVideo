package com.catclaw.video.data.provider;

public final class NodeBridge {
    static {
        System.loadLibrary("c++_shared");
        System.loadLibrary("node");
        System.loadLibrary("catclawnode");
    }

    private NodeBridge() {}

    /** 在独立线程阻塞运行 Node.js（node::Start）；argv 与桌面 node 命令一致。 */
    public static native int start(String[] arguments);
}
