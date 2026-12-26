// SPDX-License-Identifier: AGPL-3.0-only
// One HTTP/3 request over private inherited stdio. No listener, proxy or TCP fallback.
package main

import (
 "bufio"
 "context"
 "crypto/sha256"
 "crypto/subtle"
 "crypto/tls"
 "encoding/hex"
 "encoding/json"
 "errors"
 "io"
 "net/http"
 "net/url"
 "os"
 "strings"
 "sync/atomic"
 "time"

 "github.com/quic-go/quic-go/http3"
)

const maxFile int64 = 1 << 30
type request struct {
 URL, Method, Token, Pin, Digest string
 Length int64
}
type response struct {
 Status int
 Length int64
 Digest string
}
func hex32(s string) ([]byte,error) {
 if len(s)!=64 { return nil,errors.New("invalid hex") }
 return hex.DecodeString(s)
}
type countedReader struct { r io.Reader; count atomic.Int64 }
func (r *countedReader) Read(p []byte)(int,error){n,e:=r.r.Read(p);r.count.Add(int64(n));return n,e}
func run() error {
 input:=bufio.NewReaderSize(os.Stdin,8192)
 line,err:=input.ReadSlice('\n')
 if err!=nil { return err }
 var q request
 if err=json.Unmarshal(line,&q);err!=nil { return err }
 pin,err:=hex32(q.Pin);if err!=nil{return err}
 if _,err=hex32(q.Token);err!=nil{return err}
 u,err:=url.Parse(q.URL)
 if err!=nil||u.Scheme!="https"||u.Hostname()==""||u.User!=nil||u.RawQuery!=""||u.Fragment!=""||u.Opaque!="" {return errors.New("invalid origin")}
 isFile:=strings.HasPrefix(u.Path,"/v1/files/")&&len(u.Path)>len("/v1/files/")&&!strings.ContainsAny(strings.TrimPrefix(u.Path,"/v1/files/"),"/\\")
 if q.Method!="GET"&&q.Method!="PUT" || !isFile&&u.Path!="/v1/files"&&u.Path!="/v1/probe" {return errors.New("invalid route")}
 var body io.Reader
 var counted *countedReader
 if q.Method=="PUT" {
  if !isFile||q.Length<0||q.Length>maxFile {return errors.New("invalid upload")}
  if _,err=hex32(q.Digest);err!=nil{return err}
  if q.Length==0 {body=http.NoBody} else {counted=&countedReader{r:io.LimitReader(input,q.Length)};body=counted}
 } else if q.Length!=0||q.Digest!="" {return errors.New("invalid GET")}
 tlsConfig:=&tls.Config{MinVersion:tls.VersionTLS13, InsecureSkipVerify:true, VerifyConnection:func(cs tls.ConnectionState)error{
  if len(cs.PeerCertificates)==0{return errors.New("missing certificate")}
  cert:=cs.PeerCertificates[0];now:=time.Now();sum:=sha256.Sum256(cert.Raw)
  if now.Before(cert.NotBefore)||now.After(cert.NotAfter)||subtle.ConstantTimeCompare(sum[:],pin)!=1{return errors.New("certificate pin or validity mismatch")}
  return nil
 }}
 tr:=&http3.Transport{TLSClientConfig:tlsConfig,MaxResponseHeaderBytes:32<<10,DisableCompression:true}
 defer tr.Close()
 client:=&http.Client{Transport:tr,CheckRedirect:func(*http.Request,[]*http.Request)error{return http.ErrUseLastResponse}}
 ctx,cancel:=context.WithTimeout(context.Background(),30*time.Minute);defer cancel()
 req,err:=http.NewRequestWithContext(ctx,q.Method,u.String(),body);if err!=nil{return err}
 req.Header.Set("Authorization","Bearer "+q.Token)
 if q.Method=="PUT" {req.ContentLength=q.Length;req.Header.Set("X-Content-SHA256",q.Digest)}
 res,err:=client.Do(req);if err!=nil{return err};defer res.Body.Close()
 if q.Method=="PUT"&&res.StatusCode>=200&&res.StatusCode<300&&counted!=nil&&counted.count.Load()!=q.Length {return errors.New("early upload response")}
 if res.ProtoMajor!=3||res.Header.Get("Content-Encoding")!="" {return errors.New("unexpected protocol or encoding")}
 limit:=maxFile
 if !isFile||q.Method=="PUT" {limit=2<<20}
 // Never stream an unbounded response, even for errors.
 if res.ContentLength>limit{return errors.New("response too large")}
 digest:=""
 if ds:=res.Header.Values("X-Content-SHA256");len(ds)==1 {if _,err=hex32(ds[0]);err==nil{digest=ds[0]}}
 if err=json.NewEncoder(os.Stdout).Encode(response{res.StatusCode,res.ContentLength,digest});err!=nil{return err}
 n,err:=io.Copy(os.Stdout,io.LimitReader(res.Body,limit+1))
 if err!=nil{return err}
 if n>limit||res.ContentLength>=0&&n!=res.ContentLength{return errors.New("response length mismatch")}
 return nil
}
func main(){if run()!=nil {os.Exit(1)}}
