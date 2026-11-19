我想做一个在转写与翻译-原文（或者双语的原文部分）界面取词翻译的功能，点击或者选中单词后，悬浮框显示词语查询结果。
单词/词语查询使用的接口调用方式如下：
curl -X POST https://www.gkzhenti.cn/ecdict/dict/ \
  -H "Content-Type: application/json" \
  -d '{"word": "hello"}'
单词/词语查询使用的接口做成一个配置项，配置路径在订阅设置-词典，位置在翻译和存储之间。
你有什么优雅的实现方案。



